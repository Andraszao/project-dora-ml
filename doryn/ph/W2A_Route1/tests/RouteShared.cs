using System.Text;
using System.Text.Json.Nodes;
using Doryn.Automation.Actions;
using Doryn.Automation.Planning;
using Doryn.PostHorizon.W0_Seam;
using Doryn.Training;

namespace Doryn.PostHorizon.W2A_Route1;

/// <summary>Pass 2's data and Route 1's sources, loaded once for every test of this brick (about 10 seconds), and the
/// requests and scripted answers the tests share.</summary>
public static class RouteShared
{
    public const string Brick = "W2A_Route1";

    /// <summary>Names pilot A0's weights (step-03900-raw.dwt, read-only, never copied into the repository); unset, the
    /// tests that need them pass without asserting.</summary>
    public const string WeightsVariable = "DORYN_PH_A0_DWT";

    /// <summary>Names Tier 4's per-request readings of those weights under the schema mask (the <c>.plans.json</c>).</summary>
    public const string ReadingsVariable = "DORYN_PH_A0_READINGS";

    /// <summary>Names a directory outside the repository to write the measurement's tables to; unset, nothing is written.</summary>
    public const string ResultsVariable = "W2A_ROUTE1_RESULTS";

    /// <summary>Pilot A0's weights (Tier 4's readings name the same).</summary>
    public const string A0Sha256 = "40b12a2f4b366c59bfb6656df048371bff8575769e49e1ec0b55f7a6769cab87";

    private static readonly Lazy<PhData> LoadedData = new(() => PhData.Load());
    private static readonly Lazy<RouteSources> LoadedSources = new(() => RouteSources.Of(Data));
    private static readonly Lazy<Dictionary<string, string>> LoadedGolds = new(() =>
        Data.Validation.GroupBy(e => e.Request, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => Data.InView(g.First(), CueReader.View).Output, StringComparer.Ordinal));

    public static PhData Data => LoadedData.Value;

    public static RouteSources Sources => LoadedSources.Value;

    /// <summary>A validation request's gold output in register form (view 1); throws for a request that isn't one.</summary>
    public static string Gold(string request) => LoadedGolds.Value[request];

    public static bool HasGold(string request) => LoadedGolds.Value.ContainsKey(request);

    public static Example ById(string id) => Data.Validation.Single(e => e.Id == id);

    /// <summary>A P request the table isn't sure of (so the decoder answers it): replace one word by another.</summary>
    public static Example Replace => ById("p2/validation/replace/0001");

    /// <summary>A P request with a scale step whose request cues one operator (the table is sure of it).</summary>
    public static Example Scale => ById("p2/validation/sum-scale/0001");

    /// <summary>A plain U request (no register for its object), an O request and a K request; the table is sure of each.</summary>
    public static Example PlainU => ById("p2/validation/u-upper/0001");

    public static Example O => ById("p2/validation/o-file-read/0001");

    public static Example K => ById("p2/validation/two-text/0001");

    /// <summary>A request in no split, with one quoted register and no cue the lexicon knows.</summary>
    public const string Blorp = "blorp \"hello world\"";

    public const string UpperPlan = "{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\",\"action\":\"text.upper@1\",\"params\":{\"text\":\"{{ inputs.arg0 }}\"}}]}";

    /// <summary>A plan whose action needs a scope (file.read): never one Route 1 accepts.</summary>
    public const string FileRead = "{\"kind\":\"actions\",\"steps\":[{\"id\":\"a\",\"action\":\"file.read@1\",\"params\":{\"path\":\"{{ inputs.arg0 }}\"}}]}";

    public const string BrokenJson = "{\"kind\":";

    public const string NoKind = "{\"kind\":\"nope\"}";

    public const string Workflow = "{\"kind\":\"workflow\",\"workflow\":{}}";

    /// <summary>U-upper's own question: G4 grounds it only on a request that cues upper case and holds no text register.</summary>
    public const string UpperQuestion = "{\"kind\":\"reply\",\"text\":\"Which text should I convert to upper case? Please give it in quotes.\"}";

    /// <summary>A reply that is no family's: G4 can't check it, so it is accepted (and asks).</summary>
    public const string OtherQuestion = "{\"kind\":\"reply\",\"text\":\"Which one do you mean?\"}";

    /// <summary>A decoder that writes <paramref name="first"/> and, when asked, <paramref name="retry"/> (null: none).</summary>
    public static ScriptedDecoder Script(string first, string? retry = null) =>
        new(CueReader.View, _ => first, retry is null ? null : (_, _, _) => retry);

    /// <summary>A decoder that writes each validation request's gold output, and <paramref name="otherwise"/> for any other.</summary>
    public static ScriptedDecoder Golden(string otherwise = BrokenJson) =>
        new(CueReader.View, r => HasGold(r) ? Gold(r) : otherwise, (r, _, _) => HasGold(r) ? Gold(r) : otherwise, "gold");

    /// <summary>A request of exactly <paramref name="bytes"/> UTF-8 bytes (at least 8): blorp and one quoted value.</summary>
    public static string OfBytes(int bytes) => "blorp \"" + new string('a', bytes - 8) + "\"";

    public static int Utf8(string s) => Encoding.UTF8.GetByteCount(s);
}

/// <summary>An executor that records every plan it is given and runs it in the dry environment.</summary>
public sealed class RecordingExecutor : IPlanExecutor
{
    private readonly DryRunExecutor _inner = new(ActionRegistry.Default());

    public List<(ActionsPlan Plan, RequestView View)> Calls { get; } = [];

    public (JsonNode? Output, string? Error) Run(ActionsPlan plan, RequestView view)
    {
        Calls.Add((plan, view));
        return _inner.Run(plan, view);
    }
}
