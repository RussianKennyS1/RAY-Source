
namespace RAY.Models;

public sealed class MemoryEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Category { get; set; } = "General";

    public string Content { get; set; } = "";

    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public DateTime UpdatedAt { get; set; } = DateTime.Now;
}
