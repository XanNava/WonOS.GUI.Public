# Tools

PowerShell helpers for working on WonOS. None of them is part of the build. Run them from the `WonOS.GUI` folder, as
`.\Tools\<name>.ps1`.

| Script | What it is for |
|---|---|
| `Sync-RunningBranch.ps1` | snapshots both repositories to the `running_WonOS` branch and pushes it |

## Sync-RunningBranch

A watcher that keeps the branch `running_WonOS` equal to the files of the running WonOS. It builds each snapshot with a
temporary index and git plumbing, so it never touches what you have checked out: no branch switch, no staging, no change to any
file. It leaves out local state, anything a `.gitignore` ignores, large files, and any file with key-shaped text in it (named
in its log, never pushed). Where the repositories are public, what it pushes is public.

```powershell
.\Tools\Sync-RunningBranch.ps1 -Status      # is it running, and how the last snapshots went
.\Tools\Sync-RunningBranch.ps1 -Stop        # stop a running watcher
.\Tools\Sync-RunningBranch.ps1 -Once -NoPush
```

Commit on `main` only; the branch is the watcher's.
