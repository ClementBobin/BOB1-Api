namespace Bob1.Modules.Messaging.Infrastructure;

internal sealed class MessagingDbContext(DbContextOptions<MessagingDbContext> options) : DbContext(options)
{
    public DbSet<Conversation> Conversations => Set<Conversation>();
    public DbSet<Participant> Participants => Set<Participant>();
    public DbSet<Message> Messages => Set<Message>();
    public DbSet<MessageReaction> Reactions => Set<MessageReaction>();
    public DbSet<MessageAttachment> Attachments => Set<MessageAttachment>();
    public DbSet<LinkPreview> LinkPreviews => Set<LinkPreview>();
    public DbSet<Poll> Polls => Set<Poll>();
    public DbSet<PollOption> PollOptions => Set<PollOption>();
    public DbSet<PollVote> PollVotes => Set<PollVote>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Conversation>(e =>
        {
            e.ToTable("conversations");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Title).HasMaxLength(80);
            e.Property(x => x.DirectKey).HasMaxLength(80);
            e.Property(x => x.LastMessagePreview).HasMaxLength(120);
            e.HasIndex(x => x.DirectKey).IsUnique();
            e.HasIndex(x => x.TeamId).IsUnique();   // one automatic group per team (null team ids are not compared)
            e.HasMany(x => x.Participants).WithOne().HasForeignKey(x => x.ConversationId).OnDelete(DeleteBehavior.Cascade);
            e.Navigation(x => x.Participants).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        b.Entity<Participant>(e =>
        {
            e.ToTable("conversation_participants");
            e.HasKey(x => new { x.ConversationId, x.UserId });
            e.HasIndex(x => x.UserId);
        });

        b.Entity<Message>(e =>
        {
            e.ToTable("messages");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Body).HasMaxLength(4000);
            e.Ignore(x => x.IsDeleted);
            e.HasOne<Conversation>().WithMany().HasForeignKey(x => x.ConversationId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Reactions).WithOne().HasForeignKey(x => x.MessageId).OnDelete(DeleteBehavior.Cascade);
            e.Navigation(x => x.Reactions).UsePropertyAccessMode(PropertyAccessMode.Field);
            e.HasMany(x => x.Attachments).WithOne().HasForeignKey(a => a.MessageId).OnDelete(DeleteBehavior.Cascade);
            e.Navigation(x => x.Attachments).UsePropertyAccessMode(PropertyAccessMode.Field);
            e.HasOne(x => x.Preview).WithOne().HasForeignKey<LinkPreview>(x => x.MessageId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Poll).WithOne().HasForeignKey<Poll>(x => x.MessageId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.ConversationId, x.CreatedAtUtc });
        });

        b.Entity<MessageAttachment>(e =>
        {
            e.ToTable("message_attachments");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Kind).HasMaxLength(20);
            e.Property(x => x.ContentType).HasMaxLength(100);
            e.Property(x => x.FileName).HasMaxLength(200);
            e.HasIndex(x => x.MessageId);
        });

        b.Entity<MessageReaction>(e =>
        {
            e.ToTable("message_reactions");
            e.HasKey(x => new { x.MessageId, x.UserId });
            e.Property(x => x.Emoji).HasMaxLength(16);
        });

        b.Entity<LinkPreview>(e =>
        {
            e.ToTable("link_previews");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Url).HasMaxLength(2000);
            e.Property(x => x.Title).HasMaxLength(300);
            e.Property(x => x.Description).HasMaxLength(600);
            e.Property(x => x.ImageUrl).HasMaxLength(2000);
            e.Property(x => x.SiteName).HasMaxLength(100);
            e.HasIndex(x => x.MessageId).IsUnique();
        });

        b.Entity<Poll>(e =>
        {
            e.ToTable("polls");
            e.HasKey(x => x.MessageId);
            e.Property(x => x.MessageId).ValueGeneratedNever();
            e.Property(x => x.Question).HasMaxLength(300);
            e.HasMany(x => x.Options).WithOne().HasForeignKey(x => x.PollMessageId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Votes).WithOne().HasForeignKey(x => x.PollMessageId).OnDelete(DeleteBehavior.Cascade);
            e.Navigation(x => x.Options).UsePropertyAccessMode(PropertyAccessMode.Field);
            e.Navigation(x => x.Votes).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        b.Entity<PollOption>(e =>
        {
            e.ToTable("poll_options");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Text).HasMaxLength(100);
        });

        b.Entity<PollVote>(e =>
        {
            e.ToTable("poll_votes");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.HasIndex(x => new { x.OptionId, x.UserId }).IsUnique();
            e.HasIndex(x => x.UserId);
        });
    }
}
