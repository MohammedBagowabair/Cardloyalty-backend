using CardLoyalty.Application.Common.Security;

namespace CardLoyalty.Application.Features.Businesses;

public sealed record StageInput(int StampCount, string Title, string? Description);

internal static class ProgramInput
{
    /// <summary>Throws ProgramInvalidStructure with the app's ProgramIssue names in <c>error.issues</c>.</summary>
    public static void Validate(string name, int stampsRequired, IReadOnlyList<StageInput> stages, int maxStampsPerVisit)
    {
        var issues = LoyaltyProgram.ValidateStructure(stampsRequired, stages.Select(s => s.StampCount).ToList(), maxStampsPerVisit);
        if (stages.Any(s => string.IsNullOrWhiteSpace(s.Title))) issues.Add("emptyTitle");
        if (string.IsNullOrWhiteSpace(name)) issues.Add("name");
        if (issues.Count > 0)
            throw new AppException(Errors.ProgramInvalidStructure, new { issues });
    }

    public static void ApplyStages(LoyaltyProgram program, IEnumerable<StageInput> stages)
    {
        foreach (var s in stages.OrderBy(s => s.StampCount))
            program.Rewards.Add(new ProgramReward { StampThreshold = s.StampCount, Title = s.Title.Trim(), Description = s.Description?.Trim() });
    }
}

public sealed class ProgramFieldsValidator<T> : AbstractValidator<T> where T : IProgramFields
{
    public ProgramFieldsValidator()
    {
        RuleFor(x => x.Name).MaximumLength(100);
        RuleFor(x => x.Description).MaximumLength(500);
        RuleFor(x => x.CooldownMinutes).InclusiveBetween(0, 24 * 60);
        RuleFor(x => x.MaxStampsPerDay).InclusiveBetween(0, 100);
        RuleFor(x => x.Stages).NotNull().Must(s => s is null || s.Count <= 10).WithMessage("At most 10 reward stages.");
        RuleForEach(x => x.Stages).ChildRules(s =>
        {
            s.RuleFor(v => v.Title).MaximumLength(100);
            s.RuleFor(v => v.Description).MaximumLength(300);
        });
    }
}

public interface IProgramFields
{
    string Name { get; }
    string? Description { get; }
    int CooldownMinutes { get; }
    int MaxStampsPerDay { get; }
    List<StageInput> Stages { get; }
}

// ── POST /api/businesses/{id}/programs — created as draft ───────────────────

public sealed record CreateProgramCommand(int BusinessId, string Name, int StampsRequired, List<StageInput> Stages,
    string? Description, int MaxStampsPerVisit = 1, int CooldownMinutes = 30, int MaxStampsPerDay = 0)
    : IRequest<ProgramDto>, IProgramFields;

public sealed class CreateProgramValidator : AbstractValidator<CreateProgramCommand>
{
    public CreateProgramValidator() => Include(new ProgramFieldsValidator<CreateProgramCommand>());
}

public sealed class CreateProgramHandler : IRequestHandler<CreateProgramCommand, ProgramDto>
{
    private readonly IAppDbContext _db;
    private readonly IBusinessAccessService _access;

    public CreateProgramHandler(IAppDbContext db, IBusinessAccessService access)
    {
        _db = db;
        _access = access;
    }

    public async Task<ProgramDto> Handle(CreateProgramCommand request, CancellationToken ct)
    {
        await _access.RequireRoleAsync(request.BusinessId, BusinessRoles.Management, ct);
        ProgramInput.Validate(request.Name, request.StampsRequired, request.Stages, request.MaxStampsPerVisit);

        var program = new LoyaltyProgram
        {
            BusinessId = request.BusinessId,
            Name = request.Name.Trim(),
            Description = request.Description?.Trim(),
            StampsRequired = request.StampsRequired,
            MaxStampsPerVisit = request.MaxStampsPerVisit,
            CooldownMinutes = request.CooldownMinutes,
            MaxStampsPerDay = request.MaxStampsPerDay,
            Status = ProgramStatus.Draft
        };
        ProgramInput.ApplyStages(program, request.Stages);
        _db.LoyaltyPrograms.Add(program);
        await _db.SaveChangesAsync(ct);
        return ContractMapping.ToProgramDto(program);
    }
}

// ── PUT /api/programs/{id} ──────────────────────────────────────────────────

/// <summary>
/// Texts and limits can always change. Card size and stage thresholds are locked once any
/// customer holds a card (create a new program instead).
/// </summary>
public sealed record UpdateProgramCommand(int ProgramId, string Name, int StampsRequired, List<StageInput> Stages,
    string? Description, int MaxStampsPerVisit = 1, int CooldownMinutes = 30, int MaxStampsPerDay = 0)
    : IRequest<ProgramDto>, IProgramFields;

public sealed class UpdateProgramValidator : AbstractValidator<UpdateProgramCommand>
{
    public UpdateProgramValidator() => Include(new ProgramFieldsValidator<UpdateProgramCommand>());
}

public sealed class UpdateProgramHandler : IRequestHandler<UpdateProgramCommand, ProgramDto>
{
    private readonly IAppDbContext _db;
    private readonly IBusinessAccessService _access;

    public UpdateProgramHandler(IAppDbContext db, IBusinessAccessService access)
    {
        _db = db;
        _access = access;
    }

    public async Task<ProgramDto> Handle(UpdateProgramCommand request, CancellationToken ct)
    {
        var program = await _db.LoyaltyPrograms.Include(p => p.Rewards)
            .FirstOrDefaultAsync(p => p.Id == request.ProgramId, ct)
            ?? throw new AppException(Errors.ProgramNotFound);
        await _access.RequireRoleAsync(program.BusinessId, BusinessRoles.Management, ct);
        ProgramInput.Validate(request.Name, request.StampsRequired, request.Stages, request.MaxStampsPerVisit);

        var hasCards = await _db.LoyaltyCards.AnyAsync(c => c.ProgramId == program.Id, ct);
        var newThresholds = request.Stages.Select(s => s.StampCount).OrderBy(x => x).ToList();
        var oldThresholds = program.Rewards.Select(r => r.StampThreshold).OrderBy(x => x).ToList();
        var structureChanged = program.StampsRequired != request.StampsRequired || !newThresholds.SequenceEqual(oldThresholds);
        if (structureChanged && hasCards)
            throw new AppException(Errors.ProgramStructureLocked);

        program.Name = request.Name.Trim();
        program.Description = request.Description?.Trim();
        program.MaxStampsPerVisit = request.MaxStampsPerVisit;
        program.CooldownMinutes = request.CooldownMinutes;
        program.MaxStampsPerDay = request.MaxStampsPerDay;

        if (structureChanged)
        {
            _db.ProgramRewards.RemoveRange(program.Rewards.ToList());
            program.Rewards.Clear();
            program.StampsRequired = request.StampsRequired;
            ProgramInput.ApplyStages(program, request.Stages);
        }
        else
        {
            foreach (var stage in program.Rewards)
            {
                var input = request.Stages.First(s => s.StampCount == stage.StampThreshold);
                stage.Title = input.Title.Trim();
                stage.Description = input.Description?.Trim();
            }
        }

        await _db.SaveChangesAsync(ct);
        return ContractMapping.ToProgramDto(program, hasCards);
    }
}

// ── POST /api/programs/{id}/status ──────────────────────────────────────────

public sealed record SetProgramStatusCommand(int ProgramId, ProgramStatus Status) : IRequest<ProgramDto>;

public sealed class SetProgramStatusValidator : AbstractValidator<SetProgramStatusCommand>
{
    public SetProgramStatusValidator() => RuleFor(x => x.Status).IsInEnum();
}

public sealed class SetProgramStatusHandler : IRequestHandler<SetProgramStatusCommand, ProgramDto>
{
    /// <summary>Limit when the business has no paid plan (trial).</summary>
    private const int DefaultMaxActivePrograms = 2;

    private readonly IAppDbContext _db;
    private readonly IBusinessAccessService _access;

    public SetProgramStatusHandler(IAppDbContext db, IBusinessAccessService access)
    {
        _db = db;
        _access = access;
    }

    public async Task<ProgramDto> Handle(SetProgramStatusCommand request, CancellationToken ct)
    {
        var program = await _db.LoyaltyPrograms.Include(p => p.Rewards)
            .FirstOrDefaultAsync(p => p.Id == request.ProgramId, ct)
            ?? throw new AppException(Errors.ProgramNotFound);
        await _access.RequireRoleAsync(program.BusinessId, BusinessRoles.Management, ct);

        if (request.Status == ProgramStatus.Active && program.Status != ProgramStatus.Active)
        {
            var plan = await _access.GetActivePlanAsync(program.BusinessId, ct);
            var max = plan?.MaxPrograms ?? DefaultMaxActivePrograms;
            var active = await _db.LoyaltyPrograms.CountAsync(p => p.BusinessId == program.BusinessId && p.Status == ProgramStatus.Active, ct);
            if (active >= max)
                throw new AppException(Errors.PlanLimitReached, new { maxPrograms = max });
        }

        program.Status = request.Status;
        await _db.SaveChangesAsync(ct);
        var locked = await _db.LoyaltyCards.AnyAsync(c => c.ProgramId == program.Id, ct);
        return ContractMapping.ToProgramDto(program, locked);
    }
}
