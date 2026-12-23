
namespace RAY.Services;

public sealed class ModelManager
{
    private readonly AIClient _client;

    public ModelManager(AIClient client)
    {
        _client = client;
    }

    public async Task<List<string>> GetAvailableModelsAsync(
        CancellationToken cancellationToken = default)
    {
        return await _client.GetModelsAsync(cancellationToken);
    }
}
