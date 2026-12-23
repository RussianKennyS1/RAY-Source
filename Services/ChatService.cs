
using RAY.Models;

namespace RAY.Services;

public sealed class ChatService
{
    private readonly AIClient _client;
    private readonly LocalDataStore _store;

    private LocalData _data = new();

    private const string SystemPrompt = """
        Ты R.A.Y. (Remote Assistant for You).
        Ты локальный персональный ИИ-помощник пользователя.

        Основной язык общения: русский.
        Отвечай естественно, понятно и по существу.
        Учитывай предыдущие сообщения в текущем диалоге.
        Используй доступную долговременную память, когда она
        действительно относится к запросу.
        Не выдумывай результаты выполнения действий.
        Если не знаешь ответ, честно сообщи об этом.
        """;

    public Conversation? CurrentConversation { get; private set; }

    public IReadOnlyList<Conversation> Conversations =>
        _data.Conversations
            .OrderByDescending(c => c.UpdatedAt)
            .ToList();

    public IReadOnlyList<MemoryEntry> Memories => _data.Memories;

    public ChatService(AIClient client, LocalDataStore store)
    {
        _client = client;
        _store = store;
    }

    public async Task InitializeAsync(
        CancellationToken cancellationToken = default)
    {
        _data = await _store.LoadAsync(cancellationToken);

        if (_data.Conversations.Count == 0)
        {
            await StartNewConversationAsync(cancellationToken);
            return;
        }

        CurrentConversation = _data.Conversations
            .OrderByDescending(c => c.UpdatedAt)
            .First();

        EnsureSystemMessage();
    }

    public async Task StartNewConversationAsync(
        CancellationToken cancellationToken = default)
    {
        CurrentConversation = new Conversation();

        _data.Conversations.Add(CurrentConversation);

        await SaveAsync(cancellationToken);
    }

    public async Task LoadConversationAsync(
        Guid conversationId,
        CancellationToken cancellationToken = default)
    {
        var conversation = _data.Conversations
            .FirstOrDefault(c => c.Id == conversationId);

        if (conversation is null)
            throw new InvalidOperationException(
                "Диалог не найден.");

        CurrentConversation = conversation;

        EnsureSystemMessage();

        await SaveAsync(cancellationToken);
    }


    public async Task DeleteConversationAsync(
        Guid conversationId,
        CancellationToken cancellationToken = default)
    {
        _data.Conversations.RemoveAll(
            c => c.Id == conversationId);

        if (CurrentConversation?.Id == conversationId)
        {
            CurrentConversation = _data.Conversations
                .OrderByDescending(c => c.UpdatedAt)
                .FirstOrDefault();
        }

        await SaveAsync(cancellationToken);
    }


    public async Task RenameConversationAsync(
        Guid conversationId,
        string title,
        CancellationToken cancellationToken = default)
    {
        var conversation = _data.Conversations
            .FirstOrDefault(c => c.Id == conversationId);

        if (conversation is null)
            return;

        conversation.Title = title.Trim();
        conversation.UpdatedAt = DateTime.Now;

        await SaveAsync(cancellationToken);
    }


    public async Task<string> SendAsync(
        string model,
        string userMessage,
        CancellationToken cancellationToken = default)
    {
        if (CurrentConversation is null)
            await StartNewConversationAsync(cancellationToken);

        var conversation = CurrentConversation!;

        var userChatMessage = new ChatMessage
        {
            role = "user",
            content = userMessage
        };

        ChatMessage? assistantChatMessage = null;

        try
        {
            conversation.Messages.Add(userChatMessage);

            if (conversation.Messages.Count == 1)
                conversation.Title = CreateTitle(userMessage);

            conversation.UpdatedAt = DateTime.Now;

            await SaveAsync(cancellationToken);

            var requestMessages = new List<ChatMessage>
        {
            new()
            {
                role = "system",
                content = BuildSystemPrompt()
            }
        };

            requestMessages.AddRange(
                conversation.Messages.TakeLast(30));

            string response = await _client.SendMessageAsync(
                model,
                requestMessages,
                cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();

            assistantChatMessage = new ChatMessage
            {
                role = "assistant",
                content = response
            };

            conversation.Messages.Add(assistantChatMessage);
            conversation.UpdatedAt = DateTime.Now;

            await SaveAsync(cancellationToken);

            return response;
        }
        catch
        {
            // Удаляем только сообщения текущего запроса.
            conversation.Messages.Remove(userChatMessage);

            if (assistantChatMessage is not null)
                conversation.Messages.Remove(assistantChatMessage);

            try
            {
                await SaveAsync(CancellationToken.None);
            }
            catch
            {
                // Не подменяем первоначальную ошибку ошибкой сохранения.
            }

            throw;
        }
    }


    public async Task AddLocalExchangeAsync(
        string userMessage,
        string assistantMessage,
        CancellationToken cancellationToken = default)
    {
        if (CurrentConversation is null)
            await StartNewConversationAsync(cancellationToken);

        var conversation = CurrentConversation!;

        bool isFirstMessage = conversation.Messages.Count == 0;

        conversation.Messages.Add(new ChatMessage
        {
            role = "user",
            content = userMessage
        });

        conversation.Messages.Add(new ChatMessage
        {
            role = "assistant",
            content = assistantMessage
        });

        if (isFirstMessage)
            conversation.Title = CreateTitle(userMessage);

        conversation.UpdatedAt = DateTime.Now;

        await SaveAsync(cancellationToken);
    }

    public async Task AddMemoryAsync(
        string category,
        string content,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(content))
            return;

        _data.Memories.Add(new MemoryEntry
        {
            Category = category,
            Content = content.Trim()
        });

        await SaveAsync(cancellationToken);
    }

    public async Task DeleteMemoryAsync(
        Guid memoryId,
        CancellationToken cancellationToken = default)
    {
        _data.Memories.RemoveAll(m => m.Id == memoryId);

        await SaveAsync(cancellationToken);
    }

    public async Task ClearHistoryAsync(
        CancellationToken cancellationToken = default)
    {
        _data.Conversations.Clear();

        await StartNewConversationAsync(cancellationToken);
    }

    private string BuildSystemPrompt()
    {
        var prompt = SystemPrompt;

        if (_data.Memories.Count == 0)
            return prompt;

        prompt += "\n\nДОЛГОВРЕМЕННАЯ ПАМЯТЬ:\n";

        foreach (var memory in _data.Memories.Take(50))
        {
            prompt += $"- [{memory.Category}] {memory.Content}\n";
        }

        return prompt;
    }

    private void EnsureSystemMessage()
    {
        // Системный промпт формируется отдельно при каждом запросе.
        // В истории сохраняются только сообщения пользователя и ассистента.
    }

    private static string CreateTitle(string message)
    {
        string title = message.Trim()
            .Replace("\r", " ")
            .Replace("\n", " ");

        return title.Length > 45
            ? title[..45] + "..."
            : title;
    }

    private async Task SaveAsync(
        CancellationToken cancellationToken = default)
    {
        await _store.SaveAsync(_data, cancellationToken);
    }
}
