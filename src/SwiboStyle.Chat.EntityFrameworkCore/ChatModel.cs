using Microsoft.EntityFrameworkCore;

namespace SwiboStyle.Chat.EntityFrameworkCore;

/// <summary>
/// 部品の表の設定。表とマイグレーションの履歴はアプリの DbContext が持ち、アプリは自分の
/// <c>OnModelCreating</c> でこれを適用する。規則は docs/design/persistence.md にある。
/// </summary>
public static class ChatModel
{
    /// <summary>参加者・グループ・所属・チャンネル・付与の表を設定する。</summary>
    public static ModelBuilder ApplyChatModel(this ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<ParticipantRow>(e =>
        {
            e.ToTable("ChatParticipants");
            e.HasKey(p => p.Id);
            e.Property(p => p.Id).ValueGeneratedNever();
            e.Property(p => p.Handle).HasMaxLength(64);
            e.Property(p => p.DisplayName).HasMaxLength(200);
            e.Property(p => p.Kind).HasConversion<string>().HasMaxLength(16);
            e.Property(p => p.Instance).HasMaxLength(64);

            // null は一意性の比較で互いに別物として扱われるので、このインスタンスの参加者は別の索引で一意にする。
            e.HasIndex(p => p.Handle).IsUnique().HasFilter("\"Instance\" IS NULL");
            e.HasIndex(p => new { p.Instance, p.Handle }).IsUnique().HasFilter("\"Instance\" IS NOT NULL");
        });

        modelBuilder.Entity<GroupRow>(e =>
        {
            e.ToTable("ChatGroups");
            e.HasKey(g => g.Id);
            e.Property(g => g.Id).ValueGeneratedNever();
            e.Property(g => g.Name).HasMaxLength(200);
        });

        modelBuilder.Entity<GroupMembershipRow>(e =>
        {
            e.ToTable("ChatGroupMemberships");
            e.HasKey(m => new { m.GroupId, m.ParticipantId });
            e.Property(m => m.Role).HasMaxLength(64);
            e.HasOne<GroupRow>().WithMany().HasForeignKey(m => m.GroupId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<ParticipantRow>().WithMany().HasForeignKey(m => m.ParticipantId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(m => m.ParticipantId);
        });

        modelBuilder.Entity<ChannelRow>(e =>
        {
            e.ToTable("ChatChannels");
            e.HasKey(c => c.Id);
            e.Property(c => c.Id).ValueGeneratedNever();
            e.Property(c => c.Name).HasMaxLength(200);
        });

        modelBuilder.Entity<ChannelGrantRow>(e =>
        {
            e.ToTable("ChatChannelGrants", t =>
            {
                t.HasCheckConstraint(
                    "CK_ChatChannelGrants_Target",
                    "(\"TargetKind\" = 'Everyone' AND \"TargetId\" IS NULL) OR (\"TargetKind\" IN ('Participant', 'Group') AND \"TargetId\" IS NOT NULL)");
                t.HasCheckConstraint("CK_ChatChannelGrants_Level", "\"Level\" IN ('Read', 'Write')");
            });
            e.HasKey(g => g.Id);
            e.Property(g => g.Id).ValueGeneratedNever();
            e.Property(g => g.TargetKind).HasConversion<string>().HasMaxLength(16);
            e.Property(g => g.Level).HasConversion<string>().HasMaxLength(16);
            e.HasOne<ChannelRow>().WithMany().HasForeignKey(g => g.ChannelId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(g => g.ChannelId);
        });

        return modelBuilder;
    }
}
