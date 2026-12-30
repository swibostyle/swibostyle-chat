using Microsoft.EntityFrameworkCore;
using SwiboStyle.Chat.Channels;
using SwiboStyle.Chat.Participants;

namespace SwiboStyle.Chat.EntityFrameworkCore.Tests;

public sealed class ChatModelTests : IDisposable
{
    private readonly TestDb testDb = new();

    public void Dispose() => testDb.Dispose();

    private static ParticipantRow Row(string handle, string? instance = null, bool retired = false) => new()
    {
        Id = Guid.NewGuid(),
        Handle = handle,
        DisplayName = handle,
        Kind = ParticipantKind.Agent,
        Instance = instance,
        IsRetired = retired,
    };

    private static ChannelRow Channel(string name) => new() { Id = Guid.NewGuid(), Name = name };

    [Fact]
    public void LocalHandlesAreUnique()
    {
        using var db = testDb.NewContext();
        db.AddRange(Row("keiri"), Row("keiri"));

        Assert.Throws<DbUpdateException>(() => db.SaveChanges());
    }

    [Fact]
    public void TheSameHandleMayLiveOnAnotherInstance()
    {
        using var db = testDb.NewContext();
        db.AddRange(Row("keiri"), Row("keiri", "example"), Row("keiri", "other"));

        db.SaveChanges();

        Assert.Equal(3, db.Set<ParticipantRow>().Count());
    }

    [Fact]
    public void HandlesAreUniqueWithinAnotherInstance()
    {
        using var db = testDb.NewContext();
        db.AddRange(Row("keiri", "example"), Row("keiri", "example"));

        Assert.Throws<DbUpdateException>(() => db.SaveChanges());
    }

    [Theory]
    [InlineData(GrantTargetKind.Everyone, true)]
    [InlineData(GrantTargetKind.Participant, false)]
    [InlineData(GrantTargetKind.Group, false)]
    public void TheTableRejectsABrokenTarget(GrantTargetKind kind, bool withId)
    {
        using var db = testDb.NewContext();
        var channel = Channel("hall");
        db.Add(channel);
        db.Add(new ChannelGrantRow
        {
            Id = Guid.NewGuid(),
            ChannelId = channel.Id,
            TargetKind = kind,
            TargetId = withId ? Guid.NewGuid() : null,
            Level = ChannelAccessLevel.Read,
        });

        Assert.Throws<DbUpdateException>(() => db.SaveChanges());
    }

    [Fact]
    public void TheTableRejectsAnUnknownLevel()
    {
        using var db = testDb.NewContext();
        var channel = Channel("hall");
        db.Add(channel);
        db.Add(new ChannelGrantRow
        {
            Id = Guid.NewGuid(),
            ChannelId = channel.Id,
            TargetKind = GrantTargetKind.Everyone,
            TargetId = null,
            Level = (ChannelAccessLevel)0,
        });

        Assert.Throws<DbUpdateException>(() => db.SaveChanges());
    }

    [Fact]
    public void TheTableRejectsAnUnknownTargetKind()
    {
        using var db = testDb.NewContext();
        var channel = Channel("hall");
        db.Add(channel);
        db.Add(new ChannelGrantRow
        {
            Id = Guid.NewGuid(),
            ChannelId = channel.Id,
            TargetKind = (GrantTargetKind)9,
            TargetId = Guid.NewGuid(),
            Level = ChannelAccessLevel.Read,
        });

        Assert.Throws<DbUpdateException>(() => db.SaveChanges());
    }

    [Fact]
    public void GrantsRoundTripThroughTheTable()
    {
        var channel = Channel("hall");
        var someone = Guid.NewGuid();
        var team = Guid.NewGuid();
        ChannelGrant[] grants =
        [
            new(channel.Id, GrantTarget.Everyone, ChannelAccessLevel.Read),
            new(channel.Id, GrantTarget.ToParticipant(someone), ChannelAccessLevel.Write),
            new(channel.Id, GrantTarget.ToGroup(team), ChannelAccessLevel.Write),
        ];

        using (var db = testDb.NewContext())
        {
            db.Add(channel);
            db.AddRange(grants.Select(ChannelGrantRow.From));
            db.SaveChanges();
        }

        using (var db = testDb.NewContext())
        {
            var loaded = db.Set<ChannelGrantRow>().AsEnumerable().Select(r => r.ToGrant()).ToHashSet();
            Assert.Equal(grants.ToHashSet(), loaded);
        }
    }

    [Fact]
    public void EnumsAreStoredAsText()
    {
        using var db = testDb.NewContext();
        var channel = Channel("hall");
        db.Add(channel);
        db.Add(ChannelGrantRow.From(new ChannelGrant(channel.Id, GrantTarget.Everyone, ChannelAccessLevel.Write)));
        db.SaveChanges();

        var stored = db.Database
            .SqlQueryRaw<string>("SELECT \"TargetKind\" || ':' || \"Level\" AS \"Value\" FROM \"ChatChannelGrants\"")
            .Single();
        Assert.Equal("Everyone:Write", stored);
    }

    [Fact]
    public void ABrokenRowIsNotReadAsAGrant()
    {
        var row = new ChannelGrantRow
        {
            Id = Guid.NewGuid(),
            ChannelId = Guid.NewGuid(),
            TargetKind = GrantTargetKind.Group,
            TargetId = null,
            Level = ChannelAccessLevel.Read,
        };

        Assert.Throws<InvalidOperationException>(() => row.ToGrant());
    }

    [Fact]
    public void ARowWithAnUnknownLevelIsNotReadAsAGrant()
    {
        var row = new ChannelGrantRow
        {
            Id = Guid.NewGuid(),
            ChannelId = Guid.NewGuid(),
            TargetKind = GrantTargetKind.Everyone,
            TargetId = null,
            Level = (ChannelAccessLevel)0,
        };

        Assert.Throws<InvalidOperationException>(() => row.ToGrant());
    }

    [Fact]
    public async Task LevelForAsyncUsesTheSameRulesAsTheJudgement()
    {
        var hall = Channel("hall");
        var office = Channel("office");
        var group = new GroupRow { Id = Guid.NewGuid(), Name = "accounts" };
        var local = Row("keiri");
        var remote = Row("guest", "example");
        var retired = Row("old", retired: true);

        using (var db = testDb.NewContext())
        {
            db.AddRange(hall, office, group, local, remote, retired);
            db.AddRange(
                ChannelGrantRow.From(new ChannelGrant(hall.Id, GrantTarget.Everyone, ChannelAccessLevel.Write)),
                ChannelGrantRow.From(new ChannelGrant(office.Id, GrantTarget.ToGroup(group.Id), ChannelAccessLevel.Read)));
            db.AddRange(
                new GroupMembershipRow { GroupId = group.Id, ParticipantId = local.Id, Role = null },
                new GroupMembershipRow { GroupId = group.Id, ParticipantId = remote.Id, Role = null });
            await db.SaveChangesAsync();
        }

        using (var db = testDb.NewContext())
        {
            Assert.Equal(ChannelAccessLevel.Write, await db.LevelForAsync(hall.Id, local.Id));
            Assert.Equal(ChannelAccessLevel.Read, await db.LevelForAsync(office.Id, local.Id));
            Assert.Null(await db.LevelForAsync(hall.Id, remote.Id));
            Assert.Null(await db.LevelForAsync(office.Id, remote.Id));
            Assert.Null(await db.LevelForAsync(hall.Id, retired.Id));
            Assert.Null(await db.LevelForAsync(hall.Id, Guid.NewGuid()));
        }
    }

    [Fact]
    public async Task RoleHoldersAsyncFindsHoldersThroughAnotherGroup()
    {
        var office = Channel("office");
        var leads = new GroupRow { Id = Guid.NewGuid(), Name = "leads" };
        var accounts = new GroupRow { Id = Guid.NewGuid(), Name = "accounts" };
        var lead = Row("lead");
        var outsider = Row("outsider");

        using (var db = testDb.NewContext())
        {
            db.AddRange(office, leads, accounts, lead, outsider);
            db.Add(ChannelGrantRow.From(new ChannelGrant(office.Id, GrantTarget.ToGroup(leads.Id), ChannelAccessLevel.Write)));
            db.AddRange(
                new GroupMembershipRow { GroupId = leads.Id, ParticipantId = lead.Id, Role = "lead" },
                new GroupMembershipRow { GroupId = accounts.Id, ParticipantId = outsider.Id, Role = "lead" });
            await db.SaveChangesAsync();
        }

        using (var db = testDb.NewContext())
        {
            Assert.Equal([lead.Id], await db.RoleHoldersAsync(office.Id, "lead"));
        }
    }
}
