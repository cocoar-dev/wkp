namespace Wkp.Platform.Hosting;

/// <summary>Whether the schema of the database is the one this version needs.</summary>
public sealed class DatabaseState
{
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task Ready => _ready.Task;

    public bool IsReady => _ready.Task.IsCompletedSuccessfully;

    internal void SetReady() => _ready.TrySetResult();
}
