using System.Text;
using Updaemon.Configuration;
using Updaemon.IO;

namespace Updaemon.Tests.Helpers
{
    /// <summary>
    /// The one fake build of updaemon, which tests place on disk, fake releases hold and install.sh downloads: a shell
    /// script that answers <c>--version</c> as updaemon does.
    /// </summary>
    public static class FakeUpdaemonBuild
    {
        /// <summary>
        /// A build that prints <paramref name="version"/> for <c>--version</c>, or, when <paramref name="hangs"/>, never finishes
        /// it. Each time it runs it adds its arguments as a line to <paramref name="commandLog"/> when one is given, and it exits
        /// with what <paramref name="exitCodes"/> holds for the command it runs, <c>--version</c> included, else 0.
        /// </summary>
        public static string Script(UpdaemonVersion version, string? commandLog = null, IReadOnlyDictionary<string, int>? exitCodes = null, bool hangs = false)
        {
            StringBuilder script = new StringBuilder("#!/bin/sh\n");
            if (commandLog != null)
            {
                script.Append($"printf '%s\\n' \"$*\" >>'{commandLog}'\n");
            }

            // exec, so the process a smoke run kills is the one that hangs, and nothing is left running.
            script.Append($"if [ \"$1\" = {UpdaemonVersion.Flag} ]; then {(hangs ? "exec sleep 600" : $"echo {version}")}; fi\n");
            if (exitCodes is { Count: > 0 })
            {
                script.Append("case \"$1\" in\n");
                foreach ((string command, int exitCode) in exitCodes)
                {
                    script.Append($"  '{command}') exit {exitCode} ;;\n");
                }

                script.Append("esac\n");
            }

            return script.ToString();
        }

        /// <summary>Writes a build at <paramref name="path"/> that prints <paramref name="version"/>, as <c>--version</c> does; everyone may run it.</summary>
        public static void Write(string path, UpdaemonVersion version)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, Script(version));
            File.SetUnixFileMode(path, AtomicFile.Executable);
        }
    }
}
