using SwiboStyle.Chat.Channels;
using SwiboStyle.Chat.Participants;

namespace SwiboStyle.Chat.Tests;

public class ChannelAccessTests
{
    private static readonly Guid Hall = Guid.NewGuid();
    private static readonly Guid Office = Guid.NewGuid();
    private static readonly Guid Accounts = Guid.NewGuid();
    private static readonly Guid Leads = Guid.NewGuid();

    private static Participant Local(string handle, bool retired = false) =>
        new(Guid.NewGuid(), handle, handle, ParticipantKind.Agent, Instance: null, IsRetired: retired);

    private static Participant Remote(string handle) =>
        new(Guid.NewGuid(), handle, handle, ParticipantKind.Agent, Instance: "example", IsRetired: false);

    [Fact]
    public void EveryoneReachesLocalParticipants()
    {
        var p = Local("keiri");
        ChannelGrant[] grants = [new(Hall, GrantTarget.Everyone, ChannelAccessLevel.Write)];

        Assert.Equal(ChannelAccessLevel.Write, ChannelAccess.LevelFor(Hall, p, grants, []));
    }

    [Fact]
    public void EveryoneDoesNotReachParticipantsOfOtherInstances()
    {
        var p = Remote("guest");
        ChannelGrant[] grants = [new(Hall, GrantTarget.Everyone, ChannelAccessLevel.Write)];

        Assert.Null(ChannelAccess.LevelFor(Hall, p, grants, []));
    }

    [Fact]
    public void ADirectGrantReachesAParticipantOfAnotherInstance()
    {
        var p = Remote("guest");
        ChannelGrant[] grants = [new(Hall, GrantTarget.ToParticipant(p.Id), ChannelAccessLevel.Read)];

        Assert.Equal(ChannelAccessLevel.Read, ChannelAccess.LevelFor(Hall, p, grants, []));
    }

    [Fact]
    public void AGroupGrantDoesNotReachParticipantsOfOtherInstances()
    {
        var p = Remote("guest");
        ChannelGrant[] grants = [new(Office, GrantTarget.ToGroup(Accounts), ChannelAccessLevel.Write)];
        GroupMembership[] memberships = [new(Accounts, p.Id, Role: "lead")];

        Assert.Null(ChannelAccess.LevelFor(Office, p, grants, memberships));
        Assert.Empty(ChannelAccess.RoleHolders(Office, "lead", grants, memberships, [p]));
    }

    [Fact]
    public void RoleHoldersLeaveOutAParticipantOfAnotherInstanceEvenWithADirectGrant()
    {
        var p = Remote("guest");
        ChannelGrant[] grants =
        [
            new(Office, GrantTarget.ToGroup(Leads), ChannelAccessLevel.Write),
            new(Office, GrantTarget.ToParticipant(p.Id), ChannelAccessLevel.Write),
        ];
        GroupMembership[] memberships = [new(Leads, p.Id, Role: "lead")];

        Assert.Equal(ChannelAccessLevel.Write, ChannelAccess.LevelFor(Office, p, grants, memberships));
        Assert.Empty(ChannelAccess.RoleHolders(Office, "lead", grants, memberships, [p]));
    }

    [Fact]
    public void AGrantWithoutAKnownLevelReachesNobody()
    {
        var p = Local("keiri");
        Participant[] participants = [p];
        ChannelGrant[] grants = [new(Hall, GrantTarget.Everyone, (ChannelAccessLevel)0)];
        GroupMembership[] memberships = [new(Leads, p.Id, Role: "lead")];

        Assert.Null(ChannelAccess.LevelFor(Hall, p, grants, memberships));
        Assert.Empty(ChannelAccess.RoleHolders(Hall, "lead", grants, memberships, participants));
    }

    [Fact]
    public void ARetiredParticipantReachesNothing()
    {
        var p = Local("old", retired: true);
        ChannelGrant[] grants =
        [
            new(Hall, GrantTarget.Everyone, ChannelAccessLevel.Write),
            new(Hall, GrantTarget.ToParticipant(p.Id), ChannelAccessLevel.Write),
        ];

        Assert.Null(ChannelAccess.LevelFor(Hall, p, grants, []));
    }

    [Fact]
    public void AGroupGrantReachesItsMembersOnly()
    {
        var member = Local("keiri");
        var outsider = Local("other");
        ChannelGrant[] grants = [new(Office, GrantTarget.ToGroup(Accounts), ChannelAccessLevel.Write)];
        GroupMembership[] memberships = [new(Accounts, member.Id, Role: null)];

        Assert.Equal(ChannelAccessLevel.Write, ChannelAccess.LevelFor(Office, member, grants, memberships));
        Assert.Null(ChannelAccess.LevelFor(Office, outsider, grants, memberships));
    }

    [Fact]
    public void TheStrongestGrantWins()
    {
        var p = Local("keiri");
        ChannelGrant[] grants =
        [
            new(Hall, GrantTarget.Everyone, ChannelAccessLevel.Read),
            new(Hall, GrantTarget.ToGroup(Leads), ChannelAccessLevel.Write),
        ];
        GroupMembership[] memberships = [new(Leads, p.Id, Role: "lead")];

        Assert.Equal(ChannelAccessLevel.Write, ChannelAccess.LevelFor(Hall, p, grants, memberships));
    }

    [Fact]
    public void GrantsOfOtherChannelsDoNotCount()
    {
        var p = Local("keiri");
        ChannelGrant[] grants = [new(Office, GrantTarget.Everyone, ChannelAccessLevel.Write)];

        Assert.Null(ChannelAccess.LevelFor(Hall, p, grants, []));
    }

    [Fact]
    public void MembershipsOfOtherParticipantsDoNotCount()
    {
        var p = Local("keiri");
        var other = Local("other");
        ChannelGrant[] grants = [new(Office, GrantTarget.ToGroup(Accounts), ChannelAccessLevel.Write)];
        GroupMembership[] memberships = [new(Accounts, other.Id, Role: null)];

        Assert.Null(ChannelAccess.LevelFor(Office, p, grants, memberships));
    }

    [Fact]
    public void RoleHoldersComeFromGroupsGrantedTheChannel()
    {
        var lead = Local("lead");
        var accountsLead = Local("accounts-lead");
        Participant[] participants = [lead, accountsLead];
        ChannelGrant[] grants = [new(Office, GrantTarget.ToGroup(Leads), ChannelAccessLevel.Write)];
        GroupMembership[] memberships =
        [
            new(Leads, lead.Id, Role: "lead"),
            new(Accounts, accountsLead.Id, Role: "lead"),
        ];

        Assert.Equal([lead.Id], ChannelAccess.RoleHolders(Office, "lead", grants, memberships, participants));
    }

    [Fact]
    public void AChannelGrantedToEveryoneReachesRoleHoldersOfAllGroups()
    {
        var lead = Local("lead");
        var accountsLead = Local("accounts-lead");
        var plain = Local("plain");
        Participant[] participants = [lead, accountsLead, plain];
        ChannelGrant[] grants = [new(Hall, GrantTarget.Everyone, ChannelAccessLevel.Write)];
        GroupMembership[] memberships =
        [
            new(Leads, lead.Id, Role: "lead"),
            new(Accounts, accountsLead.Id, Role: "lead"),
            new(Accounts, plain.Id, Role: null),
        ];

        Assert.Equal(
            new HashSet<Guid> { lead.Id, accountsLead.Id },
            ChannelAccess.RoleHolders(Hall, "lead", grants, memberships, participants));
    }

    [Fact]
    public void RoleHoldersLeaveOutRetiredParticipantsAndOtherInstances()
    {
        var retired = Local("retired", retired: true);
        var remote = Remote("guest");
        Participant[] participants = [retired, remote];
        ChannelGrant[] grants = [new(Hall, GrantTarget.Everyone, ChannelAccessLevel.Write)];
        GroupMembership[] memberships =
        [
            new(Leads, retired.Id, Role: "lead"),
            new(Leads, remote.Id, Role: "lead"),
        ];

        Assert.Empty(ChannelAccess.RoleHolders(Hall, "lead", grants, memberships, participants));
    }
}
