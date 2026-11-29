# Continuous integration (GitHub Actions)

The workflow is in [`.github/workflows/ci.yml`](../.github/workflows/ci.yml).

## What it does

It runs on **every pull request** and on **every push to `main`**, on a Windows machine hosted by GitHub (the app is WPF, which needs Windows):

1. Checks out the code.
2. Installs the .NET 8 SDK.
3. Restores NuGet packages (cached between runs to keep runs fast).
4. Builds in **Release**: the app, `Tools/RyreapPackBuilder`, and the tests. (The test project references the other two, so building it builds all three.)
5. Runs every test with `dotnet test`.
6. Prints a summary (total / passed / failed / not run, plus the names of any failed tests) in the log and on the run's summary page.
7. Uploads the test results file (`test-results.trx`) as an artifact called **test-results**, kept for 14 days.

The check is **red** if the build has errors or any test fails. Compiler warnings alone don't fail it.

Safety settings:
- **Read-only access.** It uses `permissions: contents: read`.
- **Safe pull request trigger.** It uses `pull_request`, never `pull_request_target`.
- **No secrets, no publishing.** It uses no secrets and has no deploy, publish, or release steps.
- **Pinned actions.** Every action is pinned to a full commit SHA, with the version in a comment.
- **Time limit.** Each run stops after 15 minutes, and a new push to the same branch cancels the older run.

## Reading a failed run

1. Open the pull request and scroll to the checks near the bottom, or open the **Actions** tab.
2. Click **CI** and then **Details** (or the failed run). The run's **Summary** page shows the test counts and the names of failed tests.
3. Click the job **Build and test (Windows, .NET 8)** to see each step. The first red step is where it failed:
   - **Restore**: a package couldn't be downloaded. Usually re-running fixes it.
   - **Build (Release)**: a compile error. Search the log for `error CS`.
   - **Test**: one or more tests failed. The log shows each failure's message and stack trace.
4. To look at the full results, download the **test-results** artifact from the run's Summary page and open the `.trx` file in Visual Studio (or any text editor; it's XML).
5. Use **Re-run jobs** for a failure that looks like a GitHub hiccup (network, timeout) rather than a real problem.

## Running the same checks locally

From the repository folder (the one with `Ryreap.ModLoader.csproj`), with the .NET 8 SDK installed:

```powershell
dotnet restore Tests/Ryreap.ModLoader.Tests.csproj
```

```powershell
dotnet build Tests/Ryreap.ModLoader.Tests.csproj -c Release --no-restore
```

```powershell
dotnet test Tests/Ryreap.ModLoader.Tests.csproj -c Release --no-build --logger "trx;LogFileName=test-results.trx" --results-directory TestResults
```

Close Ryreap first if you started it from a Release build, or the build can't replace the `.exe`.

## Never give CI any MeowNet files or credentials

CI doesn't need the game, MeowNet, or the MeowNet launcher, and it must never be given any of them. The tests use temporary folders and fake files only.
- Never add `launch.token`, `client.cache`, game files, or MeowNet DLLs to the repository.
- Never add login details, tokens or passwords as repository secrets.
- Never change the workflow to download them.

If a future test seems to need the real game, it doesn't belong in CI: mark it and run it by hand on your own PC instead.
