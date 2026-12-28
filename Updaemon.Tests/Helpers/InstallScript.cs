using System.Diagnostics;
using Updaemon.Configuration;
using Updaemon.IO;

namespace Updaemon.Tests.Helpers
{
    /// <summary>
    /// The repository's install.sh, fed to /bin/bash as <c>curl … | bash</c> feeds it, on a machine whose
    /// <c>uname -s</c> and <c>uname -m</c> a test picks, against a <see cref="FakeUpdaemonRelease"/>. curl, uname,
    /// updaemon and the hash tool that system may lack are stubs first on PATH, and TMPDIR and HOME are folders of its
    /// own. Nothing real is reachable: a run first checks that bash finds each stub, and fails when a stub was asked
    /// what it cannot answer as the real command would.
    /// </summary>
    public sealed class InstallScript : IDisposable
    {
        /// <summary>
        /// Where bash looks for commands after the stubs: the system's own folders, and never /usr/local/bin or
        /// ~/.local/bin, where a real updaemon command may be.
        /// </summary>
        private const string SystemPath = "/usr/bin:/bin:/usr/sbin:/sbin";

        /// <summary>What curl, run with <c>-f</c> and not silenced, says when an address is not found.</summary>
        public const string CurlNotFound = "curl: (22) The requested URL returned error: 404";

        /// <summary>
        /// curl, serving the release mirrored beside it (<see cref="WriteMirror"/>) as GitHub would, and knowing only the
        /// flags install.sh uses. What it cannot answer as curl would it writes to stub-errors.
        /// </summary>
        private const string CurlStub = $$"""
            #!/bin/sh
            here=$(cd "$(dirname "$0")/.." && pwd)
            unknown() {
              printf 'curl stub: %s\n' "$*" | tee -a "$here/stub-errors" >&2
              exit 2
            }

            fail=0 silent=0 show_error=0 follow=0 head=0 output= format= url=
            while [ $# -gt 0 ]; do
              argument=$1
              shift
              case "$argument" in
                --*) unknown "unknown option $argument" ;;
                -?*)
                  flags=${argument#-}
                  while [ -n "$flags" ]; do
                    flag=${flags%"${flags#?}"}
                    flags=${flags#?}
                    case "$flag" in
                      f) fail=1 ;;
                      s) silent=1 ;;
                      S) show_error=1 ;;
                      L) follow=1 ;;
                      I) head=1 ;;
                      o|w)
                        # The value is the rest of the argument, or the next one.
                        if [ -n "$flags" ]; then
                          value=$flags
                          flags=
                        elif [ $# -gt 0 ]; then
                          value=$1
                          shift
                        else
                          unknown "-$flag without a value"
                        fi
                        if [ "$flag" = o ]; then output=$value; else format=$value; fi
                        ;;
                      *) unknown "unknown option -$flag" ;;
                    esac
                  done
                  ;;
                *)
                  [ -z "$url" ] || unknown "a second URL: $argument"
                  url=$argument
                  ;;
              esac
            done
            [ -n "$url" ] || unknown "no URL"

            # What -w writes: only %{url_effective} is known.
            write_out() {
              rest=$format
              while [ -n "$rest" ]; do
                case "$rest" in
                  '%{url_effective}'*) printf '%s' "$effective"; rest=${rest#'%{url_effective}'} ;;
                  %*|\\*) unknown "-w '$format', which writes more than %{url_effective}" ;;
                  *) printf '%s' "${rest%"${rest#?}"}"; rest=${rest#?} ;;
                esac
              done
            }
            (effective=; write_out >/dev/null) || exit 2

            cr=$(printf '\r')
            newline='
            '
            effective=$url headers= status= body=
            while [ -z "$status" ]; do
              case "$effective" in https://*) ;; *) unknown "not an https URL: $effective" ;; esac
              folder="$here/mirror/${effective#https://}"
              if [ -f "$folder/#location" ]; then
                target=$(cat "$folder/#location")
                headers="${headers}HTTP/2 302$cr${newline}location: $target$cr$newline$cr$newline"
                if [ "$follow" = 1 ]; then effective=$target; else status=302; fi
              elif [ -f "$folder/#body" ]; then
                headers="${headers}HTTP/2 200$cr$newline$cr$newline"
                status=200
                body="$folder/#body"
              else
                headers="${headers}HTTP/2 404$cr$newline$cr$newline"
                status=404
              fi
            done

            # Without -s, curl draws its progress meter, as its output is no terminal here.
            [ "$silent" = 1 ] || printf '  %% Total    %% Received %% Xferd  Average Speed   Time    Time     Time  Current\n' >&2
            if [ "$status" = 404 ] && [ "$fail" = 1 ]; then
              if [ "$silent" = 0 ] || [ "$show_error" = 1 ]; then
                printf '%s\n' '{{CurlNotFound}}' >&2
              fi
              # As curl, which writes no file then, but still what -w asks for.
              write_out
              exit 22
            fi

            respond() {
              if [ "$head" = 1 ]; then
                printf '%s' "$headers"
              elif [ -n "$body" ]; then
                cat "$body"
              elif [ "$status" = 404 ]; then
                printf 'Not Found'
              fi
            }
            if [ -n "$output" ]; then respond >"$output"; else respond; fi
            write_out
            """;

        /// <summary>Stands in for any updaemon on PATH, which may be a real install: install.sh runs only the build it downloaded.</summary>
        private const string UpdaemonStub = """
            #!/bin/sh
            printf 'updaemon stub: install.sh ran updaemon %s from PATH\n' "$*" | tee -a "$(dirname "$0")/../stub-errors" >&2
            exit 2
            """;

        private readonly TempFileHelper _temp = new TempFileHelper();

        /// <summary>The name of each stub, in the order they were written.</summary>
        private readonly List<string> _stubs = new List<string>();

        /// <summary>The hash tool install.sh runs on this machine, the host's own.</summary>
        private readonly string _hashTool;

        /// <param name="os">What <c>uname -s</c> says, such as <c>Linux</c>.</param>
        /// <param name="machine">What <c>uname -m</c> says, such as <c>aarch64</c>.</param>
        public InstallScript(string os, string machine)
        {
            _hashTool = HashToolOf(os);
            Directory.CreateDirectory(TempFolder);
            Directory.CreateDirectory(Home);
            WriteStub("curl", CurlStub);
            WriteStub("updaemon", UpdaemonStub);
            WriteStub("uname", $"""
                #!/bin/sh
                case "$*" in
                  -s) echo '{os}' ;;
                  -m) echo '{machine}' ;;
                  *) printf 'uname stub: %s\n' "unknown arguments: $*" | tee -a "$(dirname "$0")/../stub-errors" >&2; exit 2 ;;
                esac
                """);
            string lacking = HashToolItMayLack(os);
            WriteStub(lacking, $"""
                #!/bin/sh
                printf '%s\n' '{lacking} stub: install.sh ran {lacking}, which a {os} machine may not have' | tee -a "$(dirname "$0")/../stub-errors" >&2
                exit 127
                """);
        }

        /// <summary>The hash tool install.sh verifies a build with on a system that is <paramref name="os"/>: sha256sum, or shasum on macOS.</summary>
        private static string HashToolOf(string os) => os == "Darwin" ? "shasum" : "sha256sum";

        /// <summary>
        /// The hash tool a system may not have, so install.sh must not run it there, whatever the host has: macOS has
        /// had no sha256sum before 26, and shasum comes with Perl, which a Linux may not have.
        /// </summary>
        private static string HashToolItMayLack(string os) => os == "Darwin" ? "sha256sum" : "shasum";

        /// <summary>The folder the script makes its temporary folder in, as TMPDIR.</summary>
        public string TempFolder => _temp.GetFullPath("tmp");

        /// <summary>Its HOME.</summary>
        public string Home => _temp.GetFullPath("home");

        /// <summary>Where a <see cref="Build"/> records each command it runs.</summary>
        public string CommandLog => _temp.GetFullPath("commands");

        private string Stubs => _temp.GetFullPath("bin");

        private string StubErrors => _temp.GetFullPath("stub-errors");

        /// <summary>A folder of its own, to mount a file system over.</summary>
        public string CreateFolder(string name) => _temp.CreateTempDirectory(name);

        /// <summary>A build of updaemon that records each command it runs in <see cref="CommandLog"/>; see <see cref="FakeUpdaemonBuild.Script"/>.</summary>
        public string Build(UpdaemonVersion printed, IReadOnlyDictionary<string, int>? exitCodes = null, bool hangs = false) =>
            FakeUpdaemonBuild.Script(printed, CommandLog, exitCodes, hangs);

        /// <summary>The commands a <see cref="Build"/> was run with, a line each, in order.</summary>
        public IReadOnlyList<string> CommandsRun() => File.Exists(CommandLog) ? File.ReadAllLines(CommandLog) : Array.Empty<string>();

        /// <summary>Skips, saying why, when bash would not find the hash tool install.sh verifies a build with on this machine on the system's PATH.</summary>
        public void SkipWithoutItsHashTool() =>
            Skip.IfNot(SystemPath.Split(':').Any(folder => File.Exists(Path.Combine(folder, _hashTool))), $"{_hashTool}, which install.sh runs here, is not in {SystemPath}.");

        /// <summary>
        /// Runs install.sh against <paramref name="release"/>, with TMPDIR <paramref name="tempFolder"/> (by default
        /// <see cref="TempFolder"/>); fails when it does not finish within <paramref name="timeout"/> (by default a minute).
        /// </summary>
        public async Task<(int ExitCode, string Output, string Error)> RunAsync(FakeUpdaemonRelease release, string? tempFolder = null, TimeSpan? timeout = null)
        {
            WriteMirror(release);
            string temp = tempFolder ?? TempFolder;
            (int found, string paths, string notFound) = await RunBashAsync(temp, $"command -v {string.Join(' ', _stubs)}\n", TimeSpan.FromSeconds(10));
            Assert.True(
                found == 0 && paths.Split('\n', StringSplitOptions.RemoveEmptyEntries).SequenceEqual(_stubs.Select(stub => Path.Combine(Stubs, stub))),
                $"bash would not run the stubs, so install.sh could reach a real curl or updaemon: {paths}{notFound}");

            (int, string, string) result = await RunBashAsync(temp, File.ReadAllText(Repository.PathOf("install.sh")), timeout ?? TimeSpan.FromMinutes(1));

            Assert.False(File.Exists(StubErrors), $"install.sh asked a stub what it cannot answer: {(File.Exists(StubErrors) ? File.ReadAllText(StubErrors) : null)}");
            return result;
        }

        /// <summary>Feeds <paramref name="script"/> to /bin/bash, in the stubs' environment, and kills it and all it started when it runs past <paramref name="timeout"/>.</summary>
        private async Task<(int ExitCode, string Output, string Error)> RunBashAsync(string tempFolder, string script, TimeSpan timeout)
        {
            ProcessStartInfo startInfo = new ProcessStartInfo("/bin/bash")
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            startInfo.Environment.Clear();
            startInfo.Environment["PATH"] = $"{Stubs}:{SystemPath}";
            startInfo.Environment["HOME"] = Home;
            startInfo.Environment["TMPDIR"] = tempFolder;

            using (Process bash = Process.Start(startInfo)!)
            using (CancellationTokenSource cancellation = new CancellationTokenSource(timeout))
            {
                Task<string> output = bash.StandardOutput.ReadToEndAsync();
                Task<string> error = bash.StandardError.ReadToEndAsync();
                await bash.StandardInput.WriteAsync(script);
                bash.StandardInput.Close();
                try
                {
                    await bash.WaitForExitAsync(cancellation.Token);
                }
                catch (OperationCanceledException)
                {
                    bash.Kill(entireProcessTree: true);
                    Assert.Fail($"bash did not finish within {timeout.TotalSeconds} seconds.");
                }

                return (bash.ExitCode, await output, await error);
            }
        }

        /// <summary>
        /// Writes <paramref name="release"/> where the curl stub, which knows no addresses, reads it: a folder
        /// <c>mirror/host/path</c> for each <c>https://host/path</c>, holding what is there in <c>#body</c>, or where it
        /// redirects to in <c>#location</c>. No address's path has a <c>#</c>, so neither is ever the folder of another address.
        /// </summary>
        private void WriteMirror(FakeUpdaemonRelease release)
        {
            string mirror = _temp.GetFullPath("mirror");
            if (Directory.Exists(mirror))
            {
                Directory.Delete(mirror, recursive: true);
            }

            Write(release.Redirects, "#location");
            Write(release.Content, "#body");

            void Write(IReadOnlyDictionary<string, string> answers, string name)
            {
                foreach ((string url, string answer) in answers)
                {
                    Uri address = new Uri(url);
                    string folder = Path.Combine(mirror, address.Host + address.AbsolutePath);
                    Directory.CreateDirectory(folder);
                    File.WriteAllText(Path.Combine(folder, name), answer);
                }
            }
        }

        private void WriteStub(string name, string script)
        {
            string path = _temp.CreateTempFile(Path.Combine("bin", name), script + "\n");
            File.SetUnixFileMode(path, AtomicFile.Executable);
            _stubs.Add(name);
        }

        public void Dispose() => _temp.Dispose();
    }
}
