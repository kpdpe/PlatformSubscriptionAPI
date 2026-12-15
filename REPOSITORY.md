# Subscription API alignment

Open SubscriptionAPIService.sln: 23 Lambda projects, SubscriptionService, and 13 directly referenced sibling PlatformLibrary projects. SubscriptionService references now use the sibling PlatformLibrary. Package versions and application source are unchanged.

One root repository replaces the child repositories. Original Git metadata, nested service/library copies, child solutions, and backup project files are preserved under _git_metadata_backup/alignment-*. Backups are excluded from Git and compilation. Historical commits remain in the backups, not the new root history. PlatformLibrary remains a separate repository.

Commands:
- .\build-all-lambdas.bat Release
- .\deploy-all-lambdas.bat development Release default

Build cleans/restores/builds using one worker. Deployment includes all 23 Lambdas and fingerprints local source in this root and PlatformLibrary; no initial commit is required. Argument order: alias/configuration/profile.

Private GitHub repository: https://github.com/scanpay-io/PlatformSubscriptionAPI
Origin is configured. No initial commit or push was performed.

Checked 105 project reference paths and 23 Lambda defaults, plus Git backup/build exclusions. No builds, tests, or AWS deployments were run.

Changed: 24 .csproj files (backup/output exclusions and service library references), SubscriptionAPIService.sln, build-all-lambdas.bat, deploy-all-lambdas.bat, .gitignore, REPOSITORY.md. Obsolete child repository metadata and nested checkouts were backed up.