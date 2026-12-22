using CardLoyalty.Domain.Enums;
using CardLoyalty.Application.Common.Behaviors;
using CardLoyalty.Application.Features.Admin;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CardLoyalty.UnitTests;

public class AuditBehaviorTests
{
    [Fact]
    public async Task Successful_admin_commands_are_logged_without_passwords()
    {
        using var h = new TestHarness();
        h.ActAs(h.Owner);
        var behavior = new AuditBehavior<AdminSetPlatformRoleCommand, bool>(h.Db, h.CurrentUser, h.Time);

        await behavior.Handle(new AdminSetPlatformRoleCommand(h.Cashier.Id, PlatformRole.Support, "s@x.com", "Secret123!"),
            _ => Task.FromResult(true), CancellationToken.None);

        var entry = await h.Db.AdminAuditEntries.SingleAsync();
        Assert.Equal("SetPlatformRole", entry.Action);
        Assert.Equal(h.Owner.Id, entry.ActorUserId);
        Assert.DoesNotContain("Secret123!", entry.Details);
        Assert.Contains("s@x.com", entry.Details);
    }

    [Fact]
    public async Task Failed_commands_and_queries_are_not_logged()
    {
        using var h = new TestHarness();
        var command = new AuditBehavior<AdminSetUserActiveCommand, bool>(h.Db, h.CurrentUser, h.Time);
        await Assert.ThrowsAsync<InvalidOperationException>(() => command.Handle(
            new AdminSetUserActiveCommand(1, false), _ => throw new InvalidOperationException(), CancellationToken.None));

        var query = new AuditBehavior<AdminGetDashboardQuery, int>(h.Db, h.CurrentUser, h.Time);
        await query.Handle(new AdminGetDashboardQuery(), _ => Task.FromResult(1), CancellationToken.None);

        Assert.Empty(h.Db.AdminAuditEntries);
    }
}
