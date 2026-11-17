using BlogCms.Domain.Categories;
using BlogCms.Domain.Entities;
using BlogCms.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BlogCms.Infrastructure.Data.Configurations;

public class ArticleConfiguration : IEntityTypeConfiguration<Article>
{
    public void Configure(EntityTypeBuilder<Article> builder)
    {
        builder.Property(a => a.Title)
            .IsRequired()
            .HasMaxLength(300);

        builder.Property(a => a.Slug)
            .IsRequired()
            .HasMaxLength(300);

        builder.Property(a => a.ContentMarkdown)
            .IsRequired();

        builder.Property(a => a.Excerpt)
            .HasMaxLength(500);

        builder.Property(a => a.Origin)
            .IsRequired()
            .HasDefaultValue(ArticleOrigin.Human);

        // Slug must be unique (collisions prevented at save time).
        builder.HasIndex(a => a.Slug)
            .IsUnique();

        // Public lists filter on Status = Published and order by PublishedAt.
        // A partial index keeps that hot path fast without indexing drafts.
        // Enums are stored as strings (see AppDbContext), hence 'Published'.
        builder.HasIndex(a => a.PublishedAt)
            .HasDatabaseName("IX_Articles_Published")
            .HasFilter("\"Status\" = 'Published' AND \"PublishedAt\" IS NOT NULL");

        // Articles always have a category; the system category "undefined" is the
        // fallback for articles saved without an explicit selection.
        builder.Property(a => a.CategoryId)
            .HasDefaultValue(CategoryIds.Undefined);

        builder.HasOne(a => a.Category)
            .WithMany(c => c.Articles)
            .HasForeignKey(a => a.CategoryId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(a => a.CategoryId);

        builder.HasOne(a => a.Author)
            .WithMany(u => u.Articles)
            .HasForeignKey(a => a.AuthorId)
            .OnDelete(DeleteBehavior.Restrict);

        // Soft delete: deleted articles are hidden from normal queries.
        builder.HasQueryFilter(a => a.DeletedAt == null);
    }
}
