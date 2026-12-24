# Dot release workflow

The project owner wants each completed version pushed to [Psnastudent/dot](https://github.com/Psnastudent/dot) on GitHub.

1. Keep build products, temporary files, and model downloads on D:. Run the Release build and automated checks for each version. Use the environment settings in Build.ps1. When the installed app is running, test from the build directory without publishing over the running copy.
2. Review the staged diff for unintended changes and private data. This repository is public. Exclude credentials, personal examples, recordings, screenshots, local settings, databases, downloaded models, and compiled output. Use a GitHub no-reply author email.
3. Commit the reviewed changes for the completed version on main. Use an annotated version tag such as v1.0.1. Increment the patch number for fixes, the minor number for new features, and the major number for breaking changes.
4. Confirm origin points to the intended repository. Push main and that specific tag together. Keep local backup branches private. Do not force-push or replace existing tags.
5. Verify the remote branch and peeled tag resolve to the release commit. Report the version and commit link. If the push fails, report the actual failure and preserve the local commit for retry.
