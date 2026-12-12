using Doryn.Automation;
using Doryn.Automation.Actions;
using Doryn.Automation.Planning;
using Doryn.Automation.Routing;
using Doryn.Automation.Workflows;
using Doryn.Model;
using Doryn.Weights;

namespace Doryn.Cli;

/// <summary>
/// Everything a command needs, built from the shared options: <c>--store</c> (workflow stages, default ./workflows),
/// <c>--sandbox</c> (the only directory live workflows may touch, default ./sandbox), <c>--allow-network</c> (off by
/// default: offline-first), <c>--weights</c> (a .dwt file enabling Tier 2), <c>--no-crystallize</c>.
/// </summary>
public sealed class Runtime : IDisposable
{
    public static readonly string[] Options = ["store", "sandbox", "allow-network", "weights", "no-crystallize"];

    private readonly NetworkHttpTransport? _network;
    private readonly WeightFile? _weightFile;

    private Runtime(Args args)
    {
        Registry = ActionRegistry.Default();
        Validator = new WorkflowValidator(Registry);
        Executor = new WorkflowExecutor(Registry);
        Store = new WorkflowStore(args.Option("store", "workflows"));
        Gate = new PromotionGate(Validator, new DryRunner(Executor), Store, new SystemClock());
        SandboxRoot = Path.GetFullPath(args.Option("sandbox", "sandbox"));
        Crystallize = !args.Has("no-crystallize");
        _network = args.Has("allow-network") ? new NetworkHttpTransport() : null;
        IHttpTransport http = _network is null ? new OfflineHttpTransport() : _network;
        Live = new ActionEnvironment(new LazySandbox(SandboxRoot), http, new SystemClock());
        if (args.Option("weights") is { } path)
        {
            _weightFile = WeightFile.OpenMapped(path);
            Model = new RecurrentModel(_weightFile.Weights);
        }
    }

    public static Runtime From(Args args) => new(args);

    public ActionRegistry Registry { get; }
    public WorkflowValidator Validator { get; }
    public WorkflowExecutor Executor { get; }
    public WorkflowStore Store { get; }
    public PromotionGate Gate { get; }
    public ActionEnvironment Live { get; }
    public string SandboxRoot { get; }
    public bool Crystallize { get; }
    public bool NetworkAllowed => _network is not null;
    public RecurrentModel? Model { get; }

    public IPlanner? Planner => Model is null ? null : new LatentPlanner(new Generator(Model));

    /// <summary>The active set as loaded now, and an orchestrator over it.</summary>
    public (Orchestrator Orchestrator, ActiveSet Active) Orchestrate()
    {
        var active = Gate.LoadActive();
        var router = new DeterministicRouter(Registry, active.Loaded);
        return (new Orchestrator(router, Validator, Executor, Live, Planner, Store, Crystallize), active);
    }

    public void Dispose()
    {
        _network?.Dispose();
        _weightFile?.Dispose();
    }

    /// <summary>Creates the sandbox directory on first use, so read-only commands leave no trace on disk.</summary>
    private sealed class LazySandbox(string root) : IFileStore
    {
        private SandboxFileStore? _store;

        private SandboxFileStore Store()
        {
            Directory.CreateDirectory(root);
            return _store ??= new SandboxFileStore(root);
        }

        public string ReadText(string path) => Store().ReadText(path);
        public void WriteText(string path, string content) => Store().WriteText(path, content);
        public IReadOnlyList<string> List(string directory) => Store().List(directory);
    }
}
