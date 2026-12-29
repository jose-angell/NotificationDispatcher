using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NotificationDispatcher.Domain;

namespace NotificationDispatcher.Persistence.Configurations;

public class NotificationConfiguration : IEntityTypeConfiguration<Notification>
{
    public void Configure(EntityTypeBuilder<Notification> builder)
    {
        builder.ToTable("notifications");

        builder.HasKey(n => n.Id).HasName("pk_notifications");
        builder.Property(n => n.Id)
            .HasColumnName("id")
            .ValueGeneratedNever();

        builder.Property(n => n.Sender)
            .HasColumnName("sender")
            .HasMaxLength(Notification.SenderMaxLength)
            .IsRequired(false);

        builder.Property(n => n.Recipient)
            .HasColumnName("recipient")
            .HasMaxLength(Notification.RecipientMaxLength)
            .IsRequired();

        builder.Property(n => n.Subject)
            .HasColumnName("subject")
            .HasMaxLength(Notification.SubjectMaxLength)
            .IsRequired();

        builder.Property(n => n.Message)
            .HasColumnName("message")
            .HasColumnType("text")
            .IsRequired();

        builder.Property(n => n.Status)
            .HasColumnName("status")
            .HasConversion<string>()
            .HasMaxLength(20)
            .IsRequired();

        builder.Property(n => n.AttemptCount)
            .HasColumnName("attempt_count")
            .IsRequired();

        builder.Property(n => n.LastAttemptAt).HasColumnName("last_attempt_at");
        builder.Property(n => n.NextAttemptAt).HasColumnName("next_attempt_at");

        builder.Property(n => n.LastError)
            .HasColumnName("last_error")
            .HasMaxLength(Notification.LastErrorMaxLength);

        builder.Property(n => n.CreatedAt)
            .HasColumnName("created_at")
            .IsRequired();

        builder.Property(n => n.UpdatedAt).HasColumnName("updated_at");
        builder.Property(n => n.SentAt).HasColumnName("sent_at");

        // Concurrencia optimista con la columna de sistema xmin: PostgreSQL la cambia en cada
        // actualización, así que no se crea ninguna columna nueva.
        builder.Property<uint>("Version")
            .HasColumnName("xmin")
            .HasColumnType("xid")
            .IsRowVersion();

        builder.HasIndex(n => new { n.Status, n.NextAttemptAt })
            .HasDatabaseName("ix_notifications_status_next_attempt_at");

        builder.HasIndex(n => new { n.CreatedAt, n.Id })
            .HasDatabaseName("ix_notifications_created_at_id");
    }
}
