using System;
using System.ComponentModel.DataAnnotations;
using System.IO;
using System.Threading.Tasks;

namespace SourceGit.ViewModels
{
    public class ChangeSubmoduleUrl : Popup
    {
        public Models.Submodule Submodule
        {
            get;
        }

        [Required(ErrorMessage = "Url is required!!!")]
        [CustomValidation(typeof(ChangeSubmoduleUrl), nameof(ValidateUrl))]
        public string Url
        {
            get => _url;
            set
            {
                if (SetProperty(ref _url, value, true))
                    Account.SetURL(GetHTTPSURL(value), false);
            }
        }

        /// <summary>
        ///     Account of the submodule's HTTPS URL, kept in the parent as `credential.<url>.username` so it is already known
        ///     while the submodule is not cloned yet (`Commands.Submodule` passes it down when cloning/updating).
        /// </summary>
        public AccountSelector Account
        {
            get;
        } = new AccountSelector();

        public ChangeSubmoduleUrl(Repository repo, Models.Submodule submodule)
        {
            _repo = repo;
            _url = submodule.URL;
            Submodule = submodule;

            _ = LoadAccountAsync();
        }

        public static ValidationResult ValidateUrl(string url, ValidationContext ctx)
        {
            if (!Models.Remote.IsValidURL(url))
                return new ValidationResult("Invalid repository URL format");

            return ValidationResult.Success;
        }

        public override async Task<bool> Sure()
        {
            var urlChanged = !_url.Equals(Submodule.URL, StringComparison.Ordinal);
            var newBinding = string.IsNullOrEmpty(GetHTTPSURL(_url)) ? null : Account.Selected?.Username;
            if (!urlChanged && string.Equals(newBinding, _boundUsername, StringComparison.Ordinal))
                return true;

            using var lockWatcher = _repo.LockWatcher();
            ProgressDescription = "Change submodule's url...";

            var log = _repo.CreateLog("Change Submodule's URL");
            Use(log);

            var succ = true;
            if (urlChanged)
                succ = await new Commands.Submodule(_repo.FullPath)
                    .Use(log)
                    .SetURLAsync(Submodule.Path, _url);

            if (succ)
                await ApplyAccountAsync(newBinding, log);

            log.Complete();
            return succ;
        }

        private async Task LoadAccountAsync()
        {
            var url = GetHTTPSURL(_url);
            Account.SetURL(url, false);
            if (string.IsNullOrEmpty(url))
                return;

            var username = await new Commands.Config(_repo.FullPath).GetAsync(GetCredentialUsernameKey(url));
            if (string.IsNullOrEmpty(username))
                return;

            _boundURL = url;
            _boundUsername = username;

            // The user may have typed another URL meanwhile.
            if (url.Equals(GetHTTPSURL(_url), StringComparison.Ordinal))
                Account.Selected = Account.Accounts.Find(x => x.Username.Equals(username, StringComparison.Ordinal));
        }

        private async Task ApplyAccountAsync(string username, Models.ICommandLog log)
        {
            var url = GetHTTPSURL(_url);

            // The binding follows the URL: drop the one of the old URL.
            if (!string.IsNullOrEmpty(_boundURL) && !_boundURL.Equals(url, StringComparison.Ordinal))
                await new Commands.Config(_repo.FullPath).Use(log).SetAsync(GetCredentialUsernameKey(_boundURL), null);

            if (string.IsNullOrEmpty(url))
                return;

            if (!string.IsNullOrEmpty(username))
                await new Commands.Config(_repo.FullPath).Use(log).SetAsync(GetCredentialUsernameKey(url), username);
            else if (url.Equals(_boundURL, StringComparison.Ordinal))
                await new Commands.Config(_repo.FullPath).Use(log).SetAsync(GetCredentialUsernameKey(url), null);

            // Already cloned: its own config decides for fetch/pull/push run inside it.
            var fullpath = Path.GetFullPath(Path.Combine(_repo.FullPath, Submodule.Path));
            if (!string.IsNullOrEmpty(username) &&
                Models.Remote.TryGetHost(url, out var host) &&
                (File.Exists(Path.Combine(fullpath, ".git")) || Directory.Exists(Path.Combine(fullpath, ".git"))))
                await new Commands.Config(fullpath).Use(log).SetAsync($"credential.https://{host}.username", username);
        }

        private static string GetHTTPSURL(string url)
        {
            if (string.IsNullOrWhiteSpace(url) || !url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                return null;

            return url.Trim().TrimEnd('/');
        }

        private static string GetCredentialUsernameKey(string url)
        {
            return $"credential.{url}.username";
        }

        private readonly Repository _repo;
        private string _url;
        private string _boundURL = null;
        private string _boundUsername = null;
    }
}
