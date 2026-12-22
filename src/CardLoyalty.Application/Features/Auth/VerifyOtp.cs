using CardLoyalty.Application.Common.Options;
using CardLoyalty.Domain.Common;
using Microsoft.Extensions.Options;

namespace CardLoyalty.Application.Features.Auth;

/// <summary>Verifies the SMS/WhatsApp code and signs the user in, creating the account on first login.</summary>
public sealed record VerifyOtpCommand(string PhoneNumber, string Code, string? FullName, string? DeviceName)
    : IRequest<AuthResult>;

public sealed class VerifyOtpValidator : AbstractValidator<VerifyOtpCommand>
{
    public VerifyOtpValidator()
    {
        RuleFor(x => x.PhoneNumber).NotEmpty().MaximumLength(30);
        RuleFor(x => x.Code).NotEmpty().Matches("^[0-9]{4,8}$");
        RuleFor(x => x.FullName).MaximumLength(100);
        RuleFor(x => x.DeviceName).MaximumLength(100);
    }
}

public sealed class VerifyOtpHandler : IRequestHandler<VerifyOtpCommand, AuthResult>
{
    private readonly IAppDbContext _db;
    private readonly IPasswordHasher _hasher;
    private readonly IJwtTokenService _jwt;
    private readonly ICurrentUser _currentUser;
    private readonly TimeProvider _time;
    private readonly OtpOptions _options;

    public VerifyOtpHandler(IAppDbContext db, IPasswordHasher hasher, IJwtTokenService jwt,
        ICurrentUser currentUser, TimeProvider time, IOptions<OtpOptions> options)
    {
        _db = db;
        _hasher = hasher;
        _jwt = jwt;
        _currentUser = currentUser;
        _time = time;
        _options = options.Value;
    }

    public async Task<AuthResult> Handle(VerifyOtpCommand request, CancellationToken ct)
    {
        if (!PhoneNumber.TryNormalize(request.PhoneNumber, out var phone))
            throw new AppException(Errors.InvalidPhone);

        var now = _time.GetUtcNow().UtcDateTime;

        var otp = await _db.OtpCodes.AsNoTracking()
            .Where(o => o.PhoneNumber == phone && o.Purpose == OtpPurpose.Login && o.ConsumedAt == null)
            .OrderByDescending(o => o.CreatedAt)
            .FirstOrDefaultAsync(ct);

        if (otp is null || otp.ExpiresAt <= now)
            throw new AppException(Errors.OtpExpired);

        // Count the attempt in one atomic UPDATE before looking at the code, so parallel guesses
        // can never get past the limit (a read-then-save counter loses updates under load).
        var counted = await _db.OtpCodes
            .Where(o => o.Id == otp.Id && o.ConsumedAt == null && o.FailedAttempts < _options.MaxAttempts)
            .ExecuteUpdateAsync(u => u.SetProperty(o => o.FailedAttempts, o => o.FailedAttempts + 1), ct);
        if (counted == 0)
            throw new AppException(Errors.OtpTooManyAttempts);

        if (!_hasher.Verify(request.Code, otp.CodeHash))
        {
            var used = await _db.OtpCodes.Where(o => o.Id == otp.Id).Select(o => o.FailedAttempts).FirstAsync(ct);
            if (used >= _options.MaxAttempts)
            {
                await _db.OtpCodes.Where(o => o.Id == otp.Id && o.ConsumedAt == null)
                    .ExecuteUpdateAsync(u => u.SetProperty(o => o.ConsumedAt, now), ct);
                throw new AppException(Errors.OtpTooManyAttempts, new { attemptsLeft = 0 });
            }
            throw new AppException(Errors.OtpInvalid, new { attemptsLeft = _options.MaxAttempts - used });
        }

        // Consume atomically: a code can sign in exactly once, even when sent twice at the same moment.
        var consumed = await _db.OtpCodes
            .Where(o => o.Id == otp.Id && o.ConsumedAt == null)
            .ExecuteUpdateAsync(u => u.SetProperty(o => o.ConsumedAt, now), ct);
        if (consumed == 0)
            throw new AppException(Errors.OtpExpired);

        var fullName = request.FullName?.Trim();
        var user = await _db.Users.FirstOrDefaultAsync(u => u.PhoneNumber == phone, ct);
        var isNew = user is null;

        if (user is null)
        {
            user = new User
            {
                PhoneNumber = phone,
                FullName = fullName ?? string.Empty,
                PhoneVerifiedAt = now,
                PreferredLanguage = _currentUser.Language
            };
            _db.Users.Add(user);
        }
        else
        {
            if (!user.IsActive)
                throw new AppException(Errors.UserInactive);

            user.PhoneVerifiedAt ??= now;
            // Staff accounts are pre-created by owners with a name; keep it unless empty.
            if (string.IsNullOrWhiteSpace(user.FullName) && !string.IsNullOrWhiteSpace(fullName))
                user.FullName = fullName;
        }

        user.LastLoginAt = now;
        await _db.SaveChangesAsync(ct); // assigns user.Id for new users

        var (access, refresh, refreshExpires) =
            AuthTokenIssuer.Issue(_db, _jwt, user, now, _currentUser.IpAddress, request.DeviceName);
        await _db.SaveChangesAsync(ct);

        var me = await ContractQueries.UserAsync(_db, user.Id, ct);
        return new AuthResult(access.Token, access.ExpiresAt, refresh, refreshExpires, isNew, me);
    }
}
