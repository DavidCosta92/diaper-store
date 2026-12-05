using panialera.Services;

namespace panialera.Tests;

// The AI provider in memory: answers what the test sets and records what it was asked.
public sealed class FakeAiClient : IAiClient
{
    public const string ValidAnswer = """
        {
          "summary": "Se venden sobre todo pañales de bebé talle XXG.",
          "recommendations": [
            {
              "category": "Faltantes",
              "priority": "Alta",
              "title": "Reponer PAÑAL MARCA",
              "detail": "Se vende todos los días y queda poco.",
              "evidence": "12 unidades en 60 días, stock 1",
              "action": "Pedir 10 unidades esta semana.",
              "subject": "PAÑAL MARCA"
            },
            {
              "category": "Precios y márgenes",
              "priority": "Baja",
              "title": "Revisar el margen de las toallitas",
              "detail": "Margen más bajo que el resto.",
              "evidence": "margen 15%",
              "action": "Subir el precio un 5%.",
              "subject": "TOALLITAS"
            }
          ],
          "trends": [
            {
              "subject": "Pañal bebé",
              "metric": "Unidades por mes",
              "direction": "Sube",
              "confidence": "Baja",
              "evidence": "8 en octubre, 12 en noviembre",
              "chart": { "scope": "type", "name": "Pañal bebé", "metric": "units" }
            },
            {
              "subject": "Ventas con cliente",
              "metric": "% de ventas con cliente",
              "direction": "Estable",
              "confidence": "Media",
              "evidence": "4% todos los meses",
              "chart": { "scope": "none", "name": "", "metric": "units" }
            }
          ],
          "dataWarnings": ["Hay productos vendidos con costo $0."],
          "toApply": ["Pedí 10 PAÑAL MARCA esta semana.", "Revisá el precio de las toallitas."]
        }
        """;

    public string Provider => "Prueba";
    public List<AiRequest> Requests { get; } = new();
    public AiResponse Response { get; set; } = Answer(ValidAnswer);
    public Exception? Throw { get; set; }
    public Exception? CheckThrows { get; set; }
    public int Checks { get; private set; }

    // The models the provider lists (the first two have a price in TestDb.AiTestSettings).
    public List<AiModelInfo> Models { get; set; } =
    [
        new("modelo-1", "Modelo de prueba", new DateTime(2026, 11, 1), true),
        new("modelo-barato", "Modelo barato", new DateTime(2026, 10, 1), false),
        new("modelo-nuevo", "Modelo nuevo", new DateTime(2026, 9, 1), true),
    ];
    public Exception? ListThrows { get; set; }
    public int Lists { get; private set; }

    // While set, the call waits until it is released or cancelled.
    public TaskCompletionSource? Hold { get; set; }

    public static AiResponse Answer(string text, AiStop stop = AiStop.Completed, string reason = "end_turn",
        string? refusalCategory = null) =>
        new(text, stop, reason, "modelo-1", "msg_test", 10_000, 2_000, refusalCategory);

    public async Task<AiResponse> CompleteAsync(AiRequest request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        if (Hold != null)
        {
            try
            {
                await Hold.Task.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException ex)
            {
                // Like the real client: a cancellation arrives as an AiException.
                throw new AiException(AiErrorCode.Cancelled, "Se canceló el análisis.", ex);
            }
        }
        if (Throw != null)
            throw Throw;
        return Response;
    }

    public Task<IReadOnlyList<AiModelInfo>> ListModelsAsync(CancellationToken cancellationToken)
    {
        Lists++;
        return ListThrows == null
            ? Task.FromResult<IReadOnlyList<AiModelInfo>>(Models.ToList())
            : Task.FromException<IReadOnlyList<AiModelInfo>>(ListThrows);
    }

    public Task CheckAsync(string model, CancellationToken cancellationToken)
    {
        Checks++;
        return CheckThrows == null ? Task.CompletedTask : Task.FromException(CheckThrows);
    }
}
