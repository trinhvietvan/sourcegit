using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace SourceGit.Commands
{
    public class Submodule : Command
    {
        public Submodule(string repo)
        {
            WorkingDirectory = repo;
            Context = repo;
        }

        public async Task<bool> AddAsync(string url, string relativePath, bool recursive)
        {
            var credentials = await QueryCredentialUsernamesAsync().ConfigureAwait(false);
            var credentialArgs = BuildCredentialArgs(credentials);

            Args = $"-c protocol.file.allow=always {credentialArgs}submodule add {url.Quoted()} {relativePath.Quoted()}";

            var succ = await ExecAsync().ConfigureAwait(false);
            if (!succ)
                return false;

            if (recursive)
                Args = $"{credentialArgs}submodule update --init --recursive -- {relativePath.Quoted()}";
            else
                Args = $"{credentialArgs}submodule update --init -- {relativePath.Quoted()}";

            succ = await ExecAsync().ConfigureAwait(false);
            await InheritCredentialUsernamesAsync(credentials, [relativePath]).ConfigureAwait(false);
            return succ;
        }

        public async Task<bool> SetURLAsync(string path, string url)
        {
            Args = $"submodule set-url -- {path.Quoted()} {url.Quoted()}";
            return await ExecAsync().ConfigureAwait(false);
        }

        public async Task<bool> SetBranchAsync(string path, string branch)
        {
            if (string.IsNullOrEmpty(branch))
                Args = $"submodule set-branch -d -- {path.Quoted()}";
            else
                Args = $"submodule set-branch -b {branch.Quoted()} -- {path.Quoted()}";

            return await ExecAsync().ConfigureAwait(false);
        }

        public async Task<bool> UpdateAsync(List<string> modules, bool init, bool recursive, bool useRemote)
        {
            var credentials = await QueryCredentialUsernamesAsync().ConfigureAwait(false);

            var builder = new StringBuilder();
            builder.Append(BuildCredentialArgs(credentials));
            builder.Append("submodule update");

            if (init)
                builder.Append(" --init");
            if (recursive)
                builder.Append(" --recursive");
            if (useRemote)
                builder.Append(" --remote");
            if (modules.Count > 0)
            {
                builder.Append(" --");
                foreach (var module in modules)
                    builder.Append(' ').Append(module.Quoted());
            }

            Args = builder.ToString();

            var succ = await ExecAsync().ConfigureAwait(false);
            await InheritCredentialUsernamesAsync(credentials, modules).ConfigureAwait(false);
            return succ;
        }

        public async Task<bool> DeinitAsync(string module, bool force)
        {
            Args = force ? $"submodule deinit -f -- {module.Quoted()}" : $"submodule deinit -- {module.Quoted()}";
            return await ExecAsync().ConfigureAwait(false);
        }

        public async Task<bool> DeleteAsync(string module)
        {
            Args = $"rm -rf {module.Quoted()}";
            return await ExecAsync().ConfigureAwait(false);
        }

        /// <summary>
        ///     The submodule URL as it is written in `credential.<url>.username`, or null when it is not an HTTPS URL (only
        ///     those go through the credential helper).
        /// </summary>
        public static string GetCredentialURL(string url)
        {
            if (string.IsNullOrWhiteSpace(url) || !url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                return null;

            return url.Trim().TrimEnd('/');
        }

        /// <summary>
        ///     Key of the account bound to one submodule URL in the parent (git's urlmatch, path included), which takes
        ///     precedence over the parent's host-wide account when cloning/updating (see `QueryCredentialUsernamesAsync`).
        /// </summary>
        public static string GetCredentialUsernameKey(string credentialURL)
        {
            return $"credential.{credentialURL}.username";
        }

        /// <summary>
        ///     The `credential.<url>.username` entries of the parent repository (set when binding a hosting account to a
        ///     remote). Git clones a submodule as a separate repository that does not read the parent's config, so with
        ///     several accounts on the same host the credential helper would pick another account than the parent's.
        /// </summary>
        private async Task<List<KeyValuePair<string, string>>> QueryCredentialUsernamesAsync()
        {
            Args = @"config --local --get-regexp ""^credential\..+\.username$""";

            var rs = await ReadToEndAsync().ConfigureAwait(false);
            var entries = new List<KeyValuePair<string, string>>();
            if (!rs.IsSuccess)
                return entries;

            var lines = rs.StdOut.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            foreach (var line in lines)
            {
                var parts = line.Split(' ', 2);
                if (parts.Length == 2 && !string.IsNullOrWhiteSpace(parts[1]))
                    entries.Add(new(parts[0], parts[1].Trim()));
            }

            // For a URL matched by several entries, git's credential code takes the LAST one (not the most specific), so
            // put host-only entries first and the ones of one repository URL (a submodule's own account) after them.
            entries.Sort((l, r) => l.Key.Length.CompareTo(r.Key.Length));
            return entries;
        }

        /// <summary>
        ///     `-c` options are passed down by git to the submodule clones (and nested ones), unlike the local config.
        /// </summary>
        private static string BuildCredentialArgs(List<KeyValuePair<string, string>> credentials)
        {
            var builder = new StringBuilder();
            foreach (var (key, value) in credentials)
                builder.Append("-c ").Append($"{key}={value}".Quoted()).Append(' ');

            return builder.ToString();
        }

        /// <summary>
        ///     Binds each updated submodule (when it has no account of its own yet) to the parent's account for its URL:
        ///     the one set for that exact URL (`Change URL / Account`) or else the one of its host. Later fetch/pull/push run
        ///     inside the submodule then use the same account.
        /// </summary>
        private async Task InheritCredentialUsernamesAsync(List<KeyValuePair<string, string>> credentials, List<string> modules)
        {
            if (credentials.Count == 0)
                return;

            foreach (var module in modules)
            {
                var fullpath = Path.GetFullPath(Path.Combine(WorkingDirectory, module));
                if (!File.Exists(Path.Combine(fullpath, ".git")) && !Directory.Exists(Path.Combine(fullpath, ".git")))
                    continue;

                Args = $"-C {fullpath.Quoted()} config --get remote.origin.url";
                var url = (await ReadToEndAsync().ConfigureAwait(false)).StdOut.Trim();
                if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase) || !Models.Remote.TryGetHost(url, out var host))
                    continue;

                var key = $"credential.https://{host}.username";
                Args = $"-C {fullpath.Quoted()} config --local --get {key.Quoted()}";
                if (!string.IsNullOrWhiteSpace((await ReadToEndAsync().ConfigureAwait(false)).StdOut))
                    continue;

                // `--get-urlmatch` (run in the parent) picks the most specific `credential.<url>.username`.
                Args = $"config --get-urlmatch credential.username {url.Quoted()}";
                var username = (await ReadToEndAsync().ConfigureAwait(false)).StdOut.Trim();
                if (string.IsNullOrEmpty(username))
                    continue;

                Args = $"-C {fullpath.Quoted()} config --local {key.Quoted()} {username.Quoted()}";
                await ExecAsync().ConfigureAwait(false);
            }
        }
    }
}
