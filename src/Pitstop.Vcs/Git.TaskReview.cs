using Pitstop.Core;

namespace Pitstop.Vcs;

public sealed partial class Git
{
    public async Task<IReadOnlyList<FileChange>> CommittedWorktreeChangesAsync(string startingCommit, CancellationToken cancel = default)
    {
        WorkspaceTrust.Check(Root);
        if (!IsWorktreeCommit(startingCommit))
        {
            throw new ArgumentException("The task has no captured starting commit.", nameof(startingCommit));
        }
        GitResult result = await RunAsync(Root, ["diff", "--name-status", "--no-ext-diff", "-z", "-M", startingCommit, "HEAD", "--"], cancel: cancel);
        return result.Succeeded ? NameStatus(result.Output) : throw new IOException(result.Message);
    }
}
