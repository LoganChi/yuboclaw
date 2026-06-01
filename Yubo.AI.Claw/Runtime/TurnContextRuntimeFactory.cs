using Microsoft.Extensions.AI;

namespace Yubo.AI.Claw;

public sealed class TurnContextRuntimeFactory
{
    private readonly IChatClient _chatClient;
    private readonly Func<string> _basePromptProvider;
    private readonly Func<IReadOnlyList<PromptModuleDefinition>> _promptModuleProvider;
    private readonly Func<IReadOnlyList<SkillDefinition>> _skillProvider;
    private readonly Func<IReadOnlyList<ITool>> _toolProvider;
    private readonly Func<CapabilityCatalog> _catalogProvider;
    private readonly Func<IReadOnlyList<IToolHook>> _hookFactory;
    private readonly GoalStore _goalStore;
    private readonly GoalConfig _goalConfig;
    private readonly PromptManagementService _promptManagementService;
    private readonly CompactionPolicy? _compactionPolicy;
    private readonly TurnContextAssembler _assembler;
    private readonly int? _maxHistoryTurns;
    private readonly int? _maxIterations;

    public TurnContextRuntimeFactory(
        IChatClient chatClient,
        Func<string> basePromptProvider,
        Func<IReadOnlyList<PromptModuleDefinition>> promptModuleProvider,
        Func<IReadOnlyList<SkillDefinition>> skillProvider,
        Func<IReadOnlyList<ITool>> toolProvider,
        Func<CapabilityCatalog> catalogProvider,
        Func<IReadOnlyList<IToolHook>> hookFactory,
        GoalStore goalStore,
        GoalConfig goalConfig,
        PromptManagementService promptManagementService,
        TurnContextAssembler assembler,
        CompactionPolicy? compactionPolicy = null,
        int? maxHistoryTurns = null,
        int? maxIterations = null)
    {
        _chatClient = chatClient;
        _basePromptProvider = basePromptProvider;
        _promptModuleProvider = promptModuleProvider;
        _skillProvider = skillProvider;
        _toolProvider = toolProvider;
        _catalogProvider = catalogProvider;
        _hookFactory = hookFactory;
        _goalStore = goalStore;
        _goalConfig = goalConfig;
        _promptManagementService = promptManagementService;
        _assembler = assembler;
        _compactionPolicy = compactionPolicy;
        _maxHistoryTurns = maxHistoryTurns;
        _maxIterations = maxIterations;
    }

    public async ValueTask<TurnExecutionBundle> CreateAsync(
        Session session, string userMessage, Goal? goal = null, CancellationToken ct = default)
    {
        var request = TurnContextRequest.FromSession(session, userMessage, goal);
        var profile = await _promptManagementService.GetEffectiveProfileAsync(request.ProfileId, ct);
        var plan = _assembler.BuildPlan(
            request,
            _catalogProvider(),
            _basePromptProvider(),
            _promptModuleProvider(),
            _skillProvider(),
            _toolProvider(),
            profile);

        var hooks = _hookFactory();
        var runtime = new AgentRuntime(
            _chatClient,
            plan.VisibleTools,
            plan.SystemPrompt,
            hooks,
            maxHistoryTurns: _maxHistoryTurns,
            maxIterations: _maxIterations,
            compactionPolicy: _compactionPolicy,
            maxExposure: request.MaxToolExposure);

        var turnEngine = new TurnEngine(runtime, _goalStore, _goalConfig, _compactionPolicy, _chatClient);

        return new TurnExecutionBundle
        {
            Runtime = runtime,
            TurnEngine = turnEngine,
            Plan = plan,
            Hooks = hooks
        };
    }
}
