namespace CardLoyalty.Application.Features.Auth;

// ── Admin panel login (email + password, platform staff only) ───────────────

public sealed record AdminLoginCommand(string Email, string Password) : IRequest<AuthResult>;

public sealed class AdminLoginValidator : AbstractValidator<AdminLoginCommand>
{
    public AdminLoginValidator()
    {
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(200);
        RuleFor(x => x.Password).NotEmpty().MaximumLength(200);
    }
}

public sealed class AdminLoginHandler : IRequestHandler<AdminLoginCommand, AuthResult>
{
    // Used to keep timing similar when the email does not exist.
    private const string DummyHash = "$2a$11$C6UzMDM.H6dfI/f/IKcEeO5yQyIaUKgVjSJ2mF3zS2bJ1Kk4xHq2W";

    private readonly IAppDbContext _db;
    private readonly IPasswordHasher _hasher;
    private readonly IJwtTokenService _jwt;
    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _time;

    public AdminLoginHandler(IAppDbContext db, IPasswordHasher hasher, IJwtTokenService jwt,
        ICurrentUser currentUser, TimeProvider time)
    {
        _db = db;
        _hasher = hasher;
        _jwt = jwt;
        _currentUser = currentUser;
        _time = time;
    }

    public async Task<AuthResult> Handle(AdminLoginCommand request, CancellationToken ct)
    {
        var email = request.Email.Trim().ToLowerInvariant();
        var user = await _db.Users.FirstOrDefaultAsync(
            u => u.Email == email && u.PlatformRole != PlatformRole.None && u.PasswordHash != null, ct);

        var valid = _hasher.Verify(request.Password, user?.PasswordHash ?? DummyHash);
        if (user is null || !valid)
            throw new AppException(Errors.InvalidCredentials);
        if (!user.IsActive)
            throw new AppException(Errors.UserInactive);

        var now = _time.GetUtcNow().UtcDateTime;
        user.LastLoginAt = now;
        var (access, refresh, refreshExpires) =
            AuthTokenIssuer.Issue(_db, _jwt, user, now, _currentUser.IpAddress, "admin-panel");
        await _db.SaveChangesAsync(ct);

        var me = await ContractQueries.UserAsync(_db, user.Id, ct);
        return new AuthResult(access.Token, access.ExpiresAt, refresh, refreshExpires, false, me);
    }
}

// ── Refresh (rotation + reuse detection) ────────────────────────────────────

public sealed record RefreshSessionCommand(string RefreshToken, string? DeviceName) : IRequest<AuthResult>;

public sealed class RefreshSessionValidator : AbstractValidator<RefreshSessionCommand>
{
    public RefreshSessionValidator() => RuleFor(x => x.RefreshToken).NotEmpty().MaximumLength(500);
}

public sealed class RefreshSessionHandler : IRequestHandler<RefreshSessionCommand, AuthResult>
{
    /// <summary>Two parallel refreshes from the same app are tolerated within this window.</summary>
    private static readonly TimeSpan ReuseGrace = TimeSpan.FromSeconds(30);

    private readonly IAppDbContext _db;
    private readonly IJwtTokenService _jwt;
    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _time;

    public RefreshSessionHandler(IAppDbContext db, IJwtTokenService jwt, ICurrentUser currentUser, TimeProvider time)
    {
        _db = db;
        _jwt = jwt;
        _currentUser = currentUser;
        _time = time;
    }

    public async Task<AuthResult> Handle(RefreshSessionCommand request, CancellationToken ct)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        var hash = _jwt.HashToken(request.RefreshToken);

        var token = await _db.RefreshTokens.Include(t => t.User)
            .FirstOrDefaultAsync(t => t.TokenHash == hash, ct)
            ?? throw new AppException(Errors.InvalidRefreshToken);

        if (token.RevokedAt is not null)
        {
            // A rotated token presented again outside the grace window = probable theft:
            // revoke every session of this user.
            if (now - token.RevokedAt.Value > ReuseGrace)
            {
                var sessions = await _db.RefreshTokens
                    .Where(t => t.UserId == token.UserId && t.RevokedAt == null)
                    .ToListAsync(ct);
                foreach (var s in sessions)
                    s.RevokedAt = now;
                await _db.SaveChangesAsync(ct);
            }
            throw new AppException(Errors.InvalidRefreshToken);
        }

        if (token.ExpiresAt <= now)
            throw new AppException(Errors.InvalidRefreshToken);

        if (!token.User.IsActive)
            throw new AppException(Errors.UserInactive);

        var (access, refresh, refreshExpires) = AuthTokenIssuer.Issue(
            _db, _jwt, token.User, now, _currentUser.IpAddress, request.DeviceName ?? token.DeviceName);

        // Rotate atomically: when the same refresh token arrives twice at once, only one request
        // wins and gets a new session (a read-then-save here forked one session into several).
        var newHash = _jwt.HashToken(refresh);
        var rotated = await _db.RefreshTokens
            .Where(t => t.Id == token.Id && t.RevokedAt == null)
            .ExecuteUpdateAsync(u => u
                .SetProperty(t => t.RevokedAt, now)
                .SetProperty(t => t.ReplacedByTokenHash, newHash), ct);
        if (rotated == 0)
            throw new AppException(Errors.InvalidRefreshToken);
        token.User.LastLoginAt = now;
        await _db.SaveChangesAsync(ct);

        var me = await ContractQueries.UserAsync(_db, token.UserId, ct);
        return new AuthResult(access.Token, access.ExpiresAt, refresh, refreshExpires, false, me);
    }
}

// ── Logout ──────────────────────────────────────────────────────────────────

public sealed record LogoutCommand(string RefreshToken) : IRequest<bool>;

public sealed class LogoutHandler : IRequestHandler<LogoutCommand, bool>
{
    private readonly IAppDbContext _db;
    private readonly IJwtTokenService _jwt;
    private readonly TimeProvider _time;

    public LogoutHandler(IAppDbContext db, IJwtTokenService jwt, TimeProvider time)
    {
        _db = db;
        _jwt = jwt;
        _time = time;
    }

    public async Task<bool> Handle(LogoutCommand request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.RefreshToken))
            return true;

        var hash = _jwt.HashToken(request.RefreshToken);
        var token = await _db.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == hash, ct);
        if (token is { RevokedAt: null })
        {
            token.RevokedAt = _time.GetUtcNow().UtcDateTime;
            await _db.SaveChangesAsync(ct);
        }
        return true;
    }
}
