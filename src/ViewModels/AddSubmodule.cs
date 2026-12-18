using System;
using System.ComponentModel.DataAnnotations;
using System.IO;
using System.Threading.Tasks;

namespace SourceGit.ViewModels
{
    public class AddSubmodule : Popup
    {
        [Required(ErrorMessage = "Url is required!!!")]
        [CustomValidation(typeof(AddSubmodule), nameof(ValidateURL))]
        public string Url
        {
            get => _url;
            set
            {
                if (SetProperty(ref _url, value, true))
                    Account.SetURL(Commands.Submodule.GetCredentialURL(value), false);
            }
        }

        public string RelativePath
        {
            get => _relativePath;
            set => SetProperty(ref _relativePath, value);
        }

        public bool Recursive
        {
            get;
            set;
        }

        /// <summary>
        ///     Account to clone the submodule with (HTTPS only), for a submodule that the parent's account can not read.
        ///     Kept in the parent as `credential.<url>.username`, like `Change URL / Account` does.
        /// </summary>
        public AccountSelector Account
        {
            get;
        } = new AccountSelector();

        public AddSubmodule(Repository repo)
        {
            _repo = repo;
        }

        public static ValidationResult ValidateURL(string url, ValidationContext ctx)
        {
            if (!Models.Remote.IsValidURL(url))
                return new ValidationResult("Invalid repository URL format");

            return ValidationResult.Success;
        }

        public override async Task<bool> Sure()
        {
            using var lockWatcher = _repo.LockWatcher();
            ProgressDescription = "Adding submodule...";

            var log = _repo.CreateLog("Add Submodule");
            Use(log);

            var relativePath = _relativePath;
            if (string.IsNullOrEmpty(relativePath))
            {
                if (_url.EndsWith("/.git", StringComparison.Ordinal))
                    relativePath = Path.GetFileName(Path.GetDirectoryName(_url));
                else if (_url.EndsWith(".git", StringComparison.Ordinal))
                    relativePath = Path.GetFileNameWithoutExtension(_url);
                else
                    relativePath = Path.GetFileName(_url);
            }

            // Bound before adding: `Commands.Submodule` passes it to the clone (and copies it into the submodule's config).
            var credentialURL = Commands.Submodule.GetCredentialURL(_url);
            var username = string.IsNullOrEmpty(credentialURL) ? null : Account.Selected?.Username;
            var credentialKey = string.IsNullOrEmpty(username) ? null : Commands.Submodule.GetCredentialUsernameKey(credentialURL);
            var previousUsername = string.Empty;
            if (credentialKey != null)
            {
                previousUsername = await new Commands.Config(_repo.FullPath).GetAsync(credentialKey);
                await new Commands.Config(_repo.FullPath).Use(log).SetAsync(credentialKey, username);
            }

            var succ = await new Commands.Submodule(_repo.FullPath)
                .Use(log)
                .AddAsync(_url, relativePath, Recursive);

            // Not cloned: do not leave this account bound to a URL that was not added (a retry may pick another one).
            var fullpath = Path.GetFullPath(Path.Combine(_repo.FullPath, relativePath));
            var cloned = File.Exists(Path.Combine(fullpath, ".git")) || Directory.Exists(Path.Combine(fullpath, ".git"));
            if (!succ && !cloned && credentialKey != null && !username.Equals(previousUsername, StringComparison.Ordinal))
                await new Commands.Config(_repo.FullPath).Use(log).SetAsync(credentialKey, previousUsername);

            log.Complete();
            return succ;
        }

        private readonly Repository _repo = null;
        private string _url = string.Empty;
        private string _relativePath = string.Empty;
    }
}
