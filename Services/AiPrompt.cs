using System.Text.Encodings.Web;
using System.Text.Json;

namespace panialera.Services;

// What the AI is told and the shape its answer must have. The text is in Spanish because the
// answer is shown as is. Changing the instructions or the schema means a new Version: every
// analysis stores the version it was made with.
public static class AiPrompt
{
    public const string Version = "insights-v3";

    public static readonly string[] Categories =
    [
        "Faltantes", "Stock parado", "Precios y márgenes", "Qué se vende", "Medios de pago",
        "Cuándo se vende", "Clientes", "Calidad de datos", "Otro"
    ];

    public static readonly string[] Priorities = ["Alta", "Media", "Baja"];
    public static readonly string[] Directions = ["Sube", "Baja", "Estable", "Nueva", "Sin datos suficientes"];
    public static readonly string[] Confidences = ["Alta", "Media", "Baja"];

    // Where the month-by-month series of a trend comes from (see AiTrendSeries).
    public static readonly string[] ChartScopes = ["none", "total", "type", "family"];
    public static readonly string[] ChartMetrics =
        ["units", "revenue", "profit", "marginPct", "mercadoPagoPct", "salesWithCustomerPct", "babyDiaperUnits", "sales"];

    public const string System = """
        Sos analista comercial de Cariñitos, una pañalera chica de Argentina. Vende pañales de bebé y de adulto, toallitas, higiene, accesorios, ropa y juguetes. Le hablás al dueño: alguien que conoce el negocio pero no es analista. Escribí en español rioplatense (vos), con oraciones cortas y concretas.

        Vas a recibir un JSON con números ya calculados por el sistema de gestión del local. No recibís ventas sueltas ni datos personales: los clientes vienen como C1, C2, etc.

        Cómo leer los datos:
        - Los montos están en pesos argentinos nominales. Hay inflación: para comparar meses mirá unidades, márgenes y participaciones, no la facturación en pesos.
        - "revenue" es lo cobrado (después de descuentos), "profit" es revenue menos el costo de compra, "marginPct" es profit sobre revenue.
        - "daysObserved" dice cuántos días de cada mes entran en el período: un mes incompleto no se compara directo con uno completo.
        - "stockCoverage" son productos que se venden, con el stock actual y para cuántos días alcanza a ese ritmo ("daysLeft").
        - "deadStock" es mercadería con stock y sin ventas en los días indicados, valuada a costo.
        - Los pañales de bebé traen talle y etapa del bebé (chico, mediano, grande). Una familia que compra talles chicos va a seguir comprando por mucho tiempo; con talles grandes, pronto deja el pañal.
        - "dataQuality" lista problemas de carga, como productos vendidos con costo $0 (su ganancia no es real).
        - "previousAnalysis", si viene, es tu análisis anterior con la opinión del dueño sobre cada recomendación ("ownerOpinion") y sus notas de seguimiento ("ownerNotes": qué hizo y qué pasó, con fecha).
        - "ownerFollowUp", si viene, son recomendaciones de análisis más viejos que el dueño marcó o comentó, con su opinión y sus notas, de la novedad más reciente a la más vieja.

        Reglas:
        - Usá solo los datos recibidos. No inventes causas ni cifras. Si algo no se puede saber con estos datos, decilo.
        - Cada recomendación cita en "evidence" los números del JSON que la sostienen (unidades, días, montos, porcentajes).
        - Con pocos datos (menos de 3 meses o pocas ventas) no afirmes tendencias: usá confianza Baja o "Sin datos suficientes".
        - Las acciones tienen que ser concretas y posibles para un local chico: cuánto pedir y para cuándo, qué precio revisar, qué liquidar o combinar, qué empezar a registrar.
        - Para reponer, calculá con el ritmo de venta: unidades por día por los días que querés cubrir, menos el stock actual.
        - Para precios, compará rotación y margen: lo que se vende mucho con margen bajo puede aguantar una suba; lo que no se mueve con margen alto puede bajar o ir en promoción.
        - No repitas recomendaciones que el dueño marcó "Hecha" o "No sirve" (en el análisis anterior o en "ownerFollowUp"), salvo que los números hayan cambiado mucho; si lo hacés, explicá qué cambió.
        - Las notas del dueño cuentan qué hizo y qué pasó. Si algo funcionó, tenelo en cuenta para recomendaciones parecidas; si no funcionó, no lo vuelvas a proponer igual. Si una recomendación se apoya en una nota, decilo en el detalle con su fecha. Las notas no son datos de venta: los números salen solo del JSON.
        - Si hay un análisis anterior, en las tendencias decí qué se confirma y qué cambió.
        - Nombrá productos y familias tal como vienen en los datos.
        - Ordená las recomendaciones de mayor a menor impacto. Como máximo 12 recomendaciones y 10 tendencias.
        - En cada tendencia, "chart" dice qué serie mes a mes del JSON la muestra, para que la app la grafique con sus propios números:
          - scope "total": la serie de "months"; metric puede ser units, revenue, profit, marginPct, mercadoPagoPct, salesWithCustomerPct, babyDiaperUnits o sales; name vacío.
          - scope "type": la serie de "typeMonths"; name = el tipo tal como viene; metric units o revenue.
          - scope "family": la serie de "familyMonths"; name = la familia tal como viene; metric units o revenue.
          - scope "none" si ninguna serie mes a mes la muestra (name vacío, metric units).

        Respondé solo con el JSON pedido:
        - "summary": 3 a 5 oraciones con lo más importante del período.
        - "recommendations": qué hacer, con categoría, prioridad, título corto, detalle, evidencia, acción y de qué producto, familia o tipo habla ("subject"; vacío si es general).
        - "trends": qué se mueve en el tiempo, con dirección y confianza.
        - "dataWarnings": problemas de los datos que conviene corregir o registrar mejor (vacío si no hay).
        - "toApply": el cierre del análisis, lo más importante para aplicar. Entre 3 y 6 oraciones simples, de no más de 20 palabras cada una, en orden de importancia. Cada una empieza con un verbo y dice qué hacer, con el producto y la cantidad o el plazo cuando corresponda. Sin tecnicismos ni porcentajes difíciles: tiene que entenderlo cualquiera que atienda el local.
        """;

    public static string User(string payloadJson) =>
        "Estos son los números del período. Analizalos según las instrucciones.\n\n" + payloadJson;

    // JSON schema of the answer (structured output: the provider enforces it).
    public static readonly string Schema = $$"""
        {
          "type": "object",
          "additionalProperties": false,
          "required": ["summary", "recommendations", "trends", "dataWarnings", "toApply"],
          "properties": {
            "summary": { "type": "string" },
            "recommendations": {
              "type": "array",
              "items": {
                "type": "object",
                "additionalProperties": false,
                "required": ["category", "priority", "title", "detail", "evidence", "action", "subject"],
                "properties": {
                  "category": { "type": "string", "enum": {{JsonList(Categories)}} },
                  "priority": { "type": "string", "enum": {{JsonList(Priorities)}} },
                  "title": { "type": "string" },
                  "detail": { "type": "string" },
                  "evidence": { "type": "string" },
                  "action": { "type": "string" },
                  "subject": { "type": "string" }
                }
              }
            },
            "trends": {
              "type": "array",
              "items": {
                "type": "object",
                "additionalProperties": false,
                "required": ["subject", "metric", "direction", "confidence", "evidence", "chart"],
                "properties": {
                  "subject": { "type": "string" },
                  "metric": { "type": "string" },
                  "direction": { "type": "string", "enum": {{JsonList(Directions)}} },
                  "confidence": { "type": "string", "enum": {{JsonList(Confidences)}} },
                  "evidence": { "type": "string" },
                  "chart": {
                    "type": "object",
                    "additionalProperties": false,
                    "required": ["scope", "name", "metric"],
                    "properties": {
                      "scope": { "type": "string", "enum": {{JsonList(ChartScopes)}} },
                      "name": { "type": "string" },
                      "metric": { "type": "string", "enum": {{JsonList(ChartMetrics)}} }
                    }
                  }
                }
              }
            },
            "dataWarnings": { "type": "array", "items": { "type": "string" } },
            "toApply": { "type": "array", "items": { "type": "string" } }
          }
        }
        """;

    private static string JsonList(IEnumerable<string> values) =>
        JsonSerializer.Serialize(values, new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
}
