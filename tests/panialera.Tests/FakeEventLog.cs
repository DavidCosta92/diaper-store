using System.Text.Json;
using panialera.Services;

namespace panialera.Tests;

// The phone's event log in memory, with the same state rules as the Apps Script.
public sealed class FakeEventLog : IEventLogClient
{
    private readonly List<StoredEvent> _events = new();

    public Exception? FailOnList { get; set; }
    public Exception? FailOnMarkApplied { get; set; }

    // Runs right after an event is listed, to simulate what happens between list and claim.
    public Action<string>? AfterList { get; set; }

    // Runs right after an event is claimed, to simulate what happens between claim and apply.
    public Action<string>? AfterClaim { get; set; }

    public sealed class StoredEvent
    {
        public required string Id { get; init; }
        public required string Type { get; init; }
        public required JsonElement Payload { get; init; }
        public required string CreatedBy { get; init; }
        public string Status { get; set; } = "Pendiente";
        public string? ResultId { get; set; }
        public string? Error { get; set; }
    }

    public StoredEvent Add(object payload, string createdBy = "juana", string type = "sale", string? id = null)
    {
        var stored = new StoredEvent
        {
            Id = id ?? Guid.NewGuid().ToString(),
            Type = type,
            Payload = JsonSerializer.SerializeToElement(payload),
            CreatedBy = createdBy
        };
        _events.Add(stored);
        return stored;
    }

    public Task<IReadOnlyList<RemoteEvent>> ListPendingAsync(CancellationToken cancellationToken)
    {
        if (FailOnList != null)
            throw FailOnList;

        IReadOnlyList<RemoteEvent> pending = _events
            .Where(e => e.Status is "Pendiente" or "Aplicando")
            .Select(ToRemote)
            .ToList();
        foreach (var e in pending)
            AfterList?.Invoke(e.Id);
        return Task.FromResult(pending);
    }

    public Task<RemoteEvent> ClaimAsync(string id, CancellationToken cancellationToken)
    {
        var stored = Find(id);
        if (stored.Status is not ("Pendiente" or "Aplicando"))
            throw new EventLogException("INVALID_STATE", "El evento ya no se puede tomar.");
        stored.Status = "Aplicando";
        AfterClaim?.Invoke(id);
        return Task.FromResult(ToRemote(stored));
    }

    public Task MarkAppliedAsync(string id, string resultId, CancellationToken cancellationToken)
    {
        if (FailOnMarkApplied != null)
            throw FailOnMarkApplied;
        var stored = Find(id);
        stored.Status = "Aplicada";
        stored.ResultId = resultId;
        return Task.CompletedTask;
    }

    public Task MarkErrorAsync(string id, string message, CancellationToken cancellationToken)
    {
        var stored = Find(id);
        stored.Status = "Error";
        stored.Error = message;
        return Task.CompletedTask;
    }

    public Task RequeueAsync(string id, CancellationToken cancellationToken)
    {
        var stored = Find(id);
        stored.Status = "Pendiente";
        stored.Error = null;
        return Task.CompletedTask;
    }

    private StoredEvent Find(string id) =>
        _events.FirstOrDefault(e => e.Id == id) ?? throw new EventLogException("NOT_FOUND", "No existe ese evento.");

    private static RemoteEvent ToRemote(StoredEvent e) => new(e.Id, e.Type, e.Payload, e.Status, 1, e.CreatedBy);
}
