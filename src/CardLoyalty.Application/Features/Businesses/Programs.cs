using CardLoyalty.Application.Common.Security;
using CardLoyalty.Application.Features.Catalog;

namespace CardLoyalty.Application.Features.Businesses;

public sealed record RewardStageInput(int StampThreshold, string Title, string? Description);

public sealed record ProgramDto(
    int Id,
    int BusinessId,
    string Name,
    string? Description,
    int StampsRequired,
    int MaxStampsPerVisit,
    int MinMinutesBetweenStamps,
    int MaxStampsPerDay,
    int? RewardValidityDays,
    bool IsActive,
    int CardsCount,
    bool StructureLocked,
    IReadOnlyList<RewardStageDto> Rewards);

public sealed class ProgramInputValidator<T> : AbstractValidator<T> where T : IProgramInput
{
    public ProgramInputValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Description).MaximumLength(500);
        RuleFor(x => x.StampsRequired).InclusiveBetween(LoyaltyProgram.MinStamps, LoyaltyProgram.MaxStamps);
        RuleFor(x => x.MaxStampsPerVisit).InclusiveBetween(1, 10);
        RuleFor(x => x.MinMinutesBetweenStamps).InclusiveBetween(0, 24 * 60);
        RuleFor(x => x.MaxStampsPerDay).InclusiveBetween(0, 100);
        RuleFor(x => x.RewardValidityDays).InclusiveBetween(1, 3650).When(x => x.RewardValidityDays is not null);
        RuleFor(x => x.Rewards).NotEmpty().Must(r => r.Count <= 10).WithMessage("At most 10 reward stages.");
        RuleForEach(x => x.Rewards).ChildRules(r =>
        {
            r.RuleFor(s => s.Title).NotEmpty().MaximumLength(100);
            r.RuleFor(s => s.Description).MaximumLength(300);
        });
        RuleFor(x => x).Custom((x, ctx) =>
        {
            var thresholds = (x.Rewards ?? new List<RewardStageInput>()).Select(r => r.StampThreshold).ToList();
            foreach (var problem in LoyaltyProgram.ValidateStructure(x.StampsRequired, thresholds))
                ctx.AddFailure(nameof(IProgramInput.Rewards), problem);
        });
    }
}

public interface IProgramInput
{
    string Name { get; }
    string? Description { get; }
    int StampsRequired { get; }
    int MaxStampsPerVisit { get; }
    int MinMinutesBetweenStamps { get; }
    int MaxStampsPerDay { get; }
    int? RewardValidityDays { get; }
    List<RewardStageInput> Rewards { get; }
}

internal static class ProgramLoader
{
    public static async Task<ProgramDto> LoadAsync(IAppDbContext db, int programId, CancellationToken ct)
    {
        var p = await db.LoyaltyPrograms.AsNoTracking().Include(x => x.Rewards)
            .FirstAsync(x => x.Id == programId, ct);
        var cards = await db.LoyaltyCards.CountAsync(c => c.ProgramId == programId, ct);
        return ToDto(p, cards);
    }

    public static ProgramDto ToDto(LoyaltyProgram p, int cardsCount) => new(
        p.Id, p.BusinessId, p.Name, p.Description, p.StampsRequired, p.MaxStampsPerVisit,
        p.MinMinutesBetweenStamps, p.MaxStampsPerDay, p.RewardValidityDays, p.IsActive,
        cardsCount, cardsCount > 0,
        p.Rewards.OrderBy(r => r.StampThreshold)
            .Select(r => new RewardStageDto(r.Id, r.StampThreshold, r.Title, r.Description)).ToList());
}

// ── GET /api/businesses/{id}/programs ───────────────────────────────────────

public sealed record GetBusinessProgramsQuery(int BusinessId) : IRequest<List<ProgramDto>>;

public sealed class GetBusinessProgramsHandler : IRequestHandler<GetBusinessProgramsQuery, List<ProgramDto>>
{
    private readonly IAppDbContext _db;
    private readonly IBusinessAccessService _access;

    public GetBusinessProgramsHandler(IAppDbContext db, IBusinessAccessService access)
    {
        _db = db;
        _access = access;
    }

    public async Task<List<ProgramDto>> Handle(GetBusinessProgramsQuery request, CancellationToken ct)
    {
        await _access.RequireRoleAsync(request.BusinessId, BusinessRoles.AnyStaff, ct);

        var programs = await _db.LoyaltyPrograms.AsNoTracking().Include(p => p.Rewards)
            .Where(p => p.BusinessId == request.BusinessId)
            .OrderByDescending(p => p.IsActive).ThenBy(p => p.Id)
            .ToListAsync(ct);

        var ids = programs.Select(p => p.Id).ToList();
        var counts = await _db.LoyaltyCards.AsNoTracking()
            .Where(c => ids.Contains(c.ProgramId))
            .GroupBy(c => c.ProgramId)
            .Select(g => new { ProgramId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.ProgramId, x => x.Count, ct);

        return programs.Select(p => ProgramLoader.ToDto(p, counts.GetValueOrDefault(p.Id))).ToList();
    }
}

// ── POST /api/businesses/{id}/programs ──────────────────────────────────────

public sealed record CreateProgramCommand(
    int BusinessId,
    string Name,
    string? Description,
    int StampsRequired,
    int MaxStampsPerVisit,
    int MinMinutesBetweenStamps,
    int MaxStampsPerDay,
    int? RewardValidityDays,
    List<RewardStageInput> Rewards) : IRequest<ProgramDto>, IProgramInput;

public sealed class CreateProgramValidator : AbstractValidator<CreateProgramCommand>
{
    public CreateProgramValidator() => Include(new ProgramInputValidator<CreateProgramCommand>());
}

public sealed class CreateProgramHandler : IRequestHandler<CreateProgramCommand, ProgramDto>
{
    /// <summary>Limit when the business has no paid plan (trial).</summary>
    private const int DefaultMaxPrograms = 2;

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

        var plan = await _access.GetActivePlanAsync(request.BusinessId, ct);
        var max = plan?.MaxPrograms ?? DefaultMaxPrograms;
        var active = await _db.LoyaltyPrograms.CountAsync(p => p.BusinessId == request.BusinessId && p.IsActive, ct);
        if (active >= max)
            throw new AppException(Errors.PlanLimitReached, new { maxPrograms = max });

        var program = new LoyaltyProgram
        {
            BusinessId = request.BusinessId,
            Name = request.Name.Trim(),
            Description = request.Description?.Trim(),
            StampsRequired = request.StampsRequired,
            MaxStampsPerVisit = request.MaxStampsPerVisit,
            MinMinutesBetweenStamps = request.MinMinutesBetweenStamps,
            MaxStampsPerDay = request.MaxStampsPerDay,
            RewardValidityDays = request.RewardValidityDays,
            IsActive = true
        };
        foreach (var r in request.Rewards.OrderBy(r => r.StampThreshold))
        {
            program.Rewards.Add(new ProgramReward
            {
                StampThreshold = r.StampThreshold,
                Title = r.Title.Trim(),
                Description = r.Description?.Trim()
            });
        }

        _db.LoyaltyPrograms.Add(program);
        await _db.SaveChangesAsync(ct);
        return ProgramLoader.ToDto(program, 0);
    }
}

// ── PUT /api/businesses/{id}/programs/{programId} ───────────────────────────

/// <summary>
/// Texts and anti-fraud limits can always change. Stamp count and reward thresholds are
/// locked once any customer holds a card (create a new program instead).
/// </summary>
public sealed record UpdateProgramCommand(
    int BusinessId,
    int ProgramId,
    string Name,
    string? Description,
    int StampsRequired,
    int MaxStampsPerVisit,
    int MinMinutesBetweenStamps,
    int MaxStampsPerDay,
    int? RewardValidityDays,
    List<RewardStageInput> Rewards) : IRequest<ProgramDto>, IProgramInput;

public sealed class UpdateProgramValidator : AbstractValidator<UpdateProgramCommand>
{
    public UpdateProgramValidator() => Include(new ProgramInputValidator<UpdateProgramCommand>());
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
        await _access.RequireRoleAsync(request.BusinessId, BusinessRoles.Management, ct);

        var program = await _db.LoyaltyPrograms.Include(p => p.Rewards)
            .FirstOrDefaultAsync(p => p.Id == request.ProgramId && p.BusinessId == request.BusinessId, ct)
            ?? throw new AppException(Errors.ProgramNotFound);

        var hasCards = await _db.LoyaltyCards.AnyAsync(c => c.ProgramId == program.Id, ct);
        var newThresholds = request.Rewards.Select(r => r.StampThreshold).OrderBy(x => x).ToList();
        var oldThresholds = program.Rewards.Select(r => r.StampThreshold).OrderBy(x => x).ToList();
        var structureChanged = program.StampsRequired != request.StampsRequired ||
                               !newThresholds.SequenceEqual(oldThresholds);

        if (structureChanged && hasCards)
            throw new AppException(Errors.ProgramStructureLocked);

        program.Name = request.Name.Trim();
        program.Description = request.Description?.Trim();
        program.MaxStampsPerVisit = request.MaxStampsPerVisit;
        program.MinMinutesBetweenStamps = request.MinMinutesBetweenStamps;
        program.MaxStampsPerDay = request.MaxStampsPerDay;
        program.RewardValidityDays = request.RewardValidityDays;

        if (structureChanged)
        {
            // Safe: no cards → no customer rewards reference these stages.
            _db.ProgramRewards.RemoveRange(program.Rewards.ToList());
            program.Rewards.Clear();
            program.StampsRequired = request.StampsRequired;
            foreach (var r in request.Rewards.OrderBy(r => r.StampThreshold))
            {
                program.Rewards.Add(new ProgramReward
                {
                    StampThreshold = r.StampThreshold,
                    Title = r.Title.Trim(),
                    Description = r.Description?.Trim()
                });
            }
        }
        else
        {
            // Same ladder: update texts in place, matched by threshold.
            foreach (var stage in program.Rewards)
            {
                var input = request.Rewards.First(r => r.StampThreshold == stage.StampThreshold);
                stage.Title = input.Title.Trim();
                stage.Description = input.Description?.Trim();
            }
        }

        await _db.SaveChangesAsync(ct);
        return await ProgramLoader.LoadAsync(_db, program.Id, ct);
    }
}

// ── POST /api/businesses/{id}/programs/{programId}/activation ───────────────

public sealed record SetProgramActiveCommand(int BusinessId, int ProgramId, bool IsActive) : IRequest<ProgramDto>;

public sealed class SetProgramActiveHandler : IRequestHandler<SetProgramActiveCommand, ProgramDto>
{
    private const int DefaultMaxPrograms = 2;

    private readonly IAppDbContext _db;
    private readonly IBusinessAccessService _access;

    public SetProgramActiveHandler(IAppDbContext db, IBusinessAccessService access)
    {
        _db = db;
        _access = access;
    }

    public async Task<ProgramDto> Handle(SetProgramActiveCommand request, CancellationToken ct)
    {
        await _access.RequireRoleAsync(request.BusinessId, BusinessRoles.Management, ct);

        var program = await _db.LoyaltyPrograms
            .FirstOrDefaultAsync(p => p.Id == request.ProgramId && p.BusinessId == request.BusinessId, ct)
            ?? throw new AppException(Errors.ProgramNotFound);

        if (request.IsActive && !program.IsActive)
        {
            var plan = await _access.GetActivePlanAsync(request.BusinessId, ct);
            var max = plan?.MaxPrograms ?? DefaultMaxPrograms;
            var active = await _db.LoyaltyPrograms.CountAsync(p => p.BusinessId == request.BusinessId && p.IsActive, ct);
            if (active >= max)
                throw new AppException(Errors.PlanLimitReached, new { maxPrograms = max });
        }

        program.IsActive = request.IsActive;
        await _db.SaveChangesAsync(ct);
        return await ProgramLoader.LoadAsync(_db, program.Id, ct);
    }
}
