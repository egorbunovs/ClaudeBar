using System.IO;
using System.Text.Json;

namespace ClaudeBar.Services;

/// <summary>
/// A way in for the user's own programs, such as a phone app that wants to switch accounts.
///
/// Three small files under %LOCALAPPDATA%\ClaudeBar\door, readable by this Windows user only:
/// <c>accounts.json</c> says who can be switched to, <c>switch.json</c> asks for one of them and
/// is taken away at once, <c>result.json</c> answers. Names and ids only: nothing from the
/// credentials file ever passes through here, and a request can only name an account that is
/// already stored. Whoever can write here could just as well write the credentials themselves.
/// </summary>
public sealed class Door : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly string _dir;
    private readonly FileSystemWatcher? _watcher;
    private readonly object _lock = new();
    private string _written = "";

    /// <summary>Raised off the UI thread: the id of the request and the uuid of the account.</summary>
    public event Action<string, string>? Asked;

    private sealed record Entry(string Id, string Name);
    private sealed record Who(int Pid, IReadOnlyList<Entry> Accounts);
    private sealed record Request(string? Id, string? Account);
    private sealed record Answer(string Id, bool IsOk, string Message, long Time);

    public Door(string? dir = null)
    {
        _dir = dir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClaudeBar", "door");
        try
        {
            Directory.CreateDirectory(_dir);
            // Asked while nobody was here: whoever did has long given up waiting.
            File.Delete(RequestPath);

            _watcher = new FileSystemWatcher(_dir, "switch.json") { EnableRaisingEvents = true };
            _watcher.Created += (_, _) => Look();
            _watcher.Changed += (_, _) => Look();
            _watcher.Renamed += (_, _) => Look();
        }
        catch
        {
            // Without the door the pill works as ever.
            _watcher = null;
        }
    }

    private string RequestPath => Path.Combine(_dir, "switch.json");

    private void Look()
    {
        Request? request = null;
        lock (_lock)
        {
            // Several events may tell of one file, and it may still be in the writer's hands.
            for (var attempt = 0; attempt < 10 && File.Exists(RequestPath); attempt++)
            {
                try
                {
                    request = JsonSerializer.Deserialize<Request>(File.ReadAllText(RequestPath), Json);
                    File.Delete(RequestPath);
                    break;
                }
                catch (IOException) { Thread.Sleep(30); }
                catch (UnauthorizedAccessException) { Thread.Sleep(30); }
                catch (JsonException) { Thread.Sleep(30); }
            }
        }

        if (request is { Id: { Length: > 0 } id, Account: { Length: > 0 } account }) Asked?.Invoke(id, account);
    }

    /// <summary>Who can be switched to. Written only when it has changed.</summary>
    public void Show(IEnumerable<(string Uuid, string Label)> accounts)
    {
        if (_watcher is null) return;
        Write("accounts.json", JsonSerializer.Serialize(
            new Who(Environment.ProcessId, accounts.Select(a => new Entry(a.Uuid, a.Label)).ToList()), Json), ref _written);
    }

    public void Reply(string id, bool ok, string message)
    {
        var last = "";
        Write("result.json", JsonSerializer.Serialize(
            new Answer(id, ok, message, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()), Json), ref last);
    }

    private void Write(string name, string text, ref string last)
    {
        if (text == last) return;
        try
        {
            var path = Path.Combine(_dir, name);
            File.WriteAllText(path + ".tmp", text);
            File.Move(path + ".tmp", path, overwrite: true);
            last = text;
        }
        catch { /* tried again with the next render */ }
    }

    public void Dispose() => _watcher?.Dispose();
}
