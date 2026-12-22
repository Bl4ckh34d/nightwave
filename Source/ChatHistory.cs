namespace Nightwave;

// The queue is already saved in inbox.json. Only link positions to displayed
// rows so loading a private, older inbox can never create a new public post.
internal sealed record ChatArchive(ChatLine[] Posts, long[] Requests, SavedReactions[]? Votes = null);

internal sealed class ChatHistory
{
    readonly string path = Path.Combine(Paths.Data, "chat.json");
    readonly ListenerInbox inbox;
    Task writing = Task.CompletedTask;
    long saved, nextCheck;

    internal ChatHistory(ListenerInbox inbox)
    {
        this.inbox = inbox;
        try
        {
            if (File.Exists(path) && new FileInfo(path).Length <= 2 * 1024 * 1024 &&
                JsonSerializer.Deserialize<ChatArchive>(File.ReadAllBytes(path)) is { Posts: not null, Requests: not null } history)
                inbox.Restore(history);
        }
        catch (Exception e) { Paths.Log("Cannot load chat history: " + e.GetType().Name); }
        saved = inbox.Chat.Revision;
    }

    // The player timer coalesces bursts. No disk I/O or queue lock on the mixer.
    internal void Checkpoint()
    {
        if (Environment.TickCount64 < nextCheck || !writing.IsCompleted || saved == inbox.Chat.Revision) return;
        nextCheck = Environment.TickCount64 + 750;
        writing = Task.Run(Save);
    }
    internal async Task Flush()
    {
        await writing;
        if (saved != inbox.Chat.Revision) await (writing = Task.Run(Save));
    }
    void Save()
    {
        try
        {
            long revision = inbox.Chat.Revision;
            var history = inbox.Snapshot();
            if (history.Posts.Length == 0)
            {
                File.Delete(path);
                File.Delete(path + ".new");
            }
            else
            {
                File.WriteAllBytes(path + ".new", JsonSerializer.SerializeToUtf8Bytes(history));
                File.Move(path + ".new", path, true);
            }
            saved = revision;
        }
        catch (Exception e) { Paths.Log("Cannot save chat history: " + e.GetType().Name); }
    }
}
