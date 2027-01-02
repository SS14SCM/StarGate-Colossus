using System.Threading.Tasks;
using Content.Server.Chat.Managers;
using Content.Shared.CCVar;
using Content.Shared.Chat;
using Discord.WebSocket;
using Robust.Shared.Asynchronous;
using Robust.Shared.Configuration;
using Robust.Shared.Network;
using Robust.Shared.Utility; // SCM

namespace Content.Server.Discord.DiscordLink;

public sealed partial class DiscordChatLink : IPostInjectInit
{
    [Dependency] private DiscordLink _discordLink = default!;
    [Dependency] private IConfigurationManager _configurationManager = default!;
    [Dependency] private IChatManager _chatManager = default!;
    [Dependency] private ITaskManager _taskManager = default!;
    [Dependency] private ILogManager _logManager = default!;

    private ISawmill _sawmill = default!;

    private ulong? _oocChannelId;
    private ulong? _adminChannelId;
    private ulong? _ahelpChannelId;
    private ulong? _deadChatChannelId;

    // SCM-start
    // Access the active round's threads only on the game thread.
    private readonly Dictionary<NetUserId, AhelpThread> _ahelpThreads = new();

    private sealed class AhelpThread
    {
        public ulong? Id;
        public Task Tail = Task.CompletedTask;
    }
    // SCM-end

    public void Initialize()
    {
        _discordLink.OnMessageReceived += OnMessageReceived;

        _configurationManager.OnValueChanged(CCVars.OocDiscordChannelId, OnOocChannelIdChanged, true);
        _configurationManager.OnValueChanged(CCVars.AdminChatDiscordChannelId, OnAdminChannelIdChanged, true);
        _configurationManager.OnValueChanged(CCVars.AhelpDiscordChannelId, OnAhelpChannelIdChanged, true);
        _configurationManager.OnValueChanged(CCVars.DeadChatDiscordChannelId, OnDeadChatChannelIdChanged, true);
    }

    public void Shutdown()
    {
        _discordLink.OnMessageReceived -= OnMessageReceived;
        ResetAhelpThreads(); // SCM

        _configurationManager.UnsubValueChanged(CCVars.OocDiscordChannelId, OnOocChannelIdChanged);
        _configurationManager.UnsubValueChanged(CCVars.AdminChatDiscordChannelId, OnAdminChannelIdChanged);
        _configurationManager.UnsubValueChanged(CCVars.AhelpDiscordChannelId, OnAhelpChannelIdChanged);
        _configurationManager.UnsubValueChanged(CCVars.DeadChatDiscordChannelId, OnDeadChatChannelIdChanged);
    }

    private void OnOocChannelIdChanged(string channelId)
    {
        if (string.IsNullOrEmpty(channelId))
        {
            _oocChannelId = null;
            return;
        }

        _oocChannelId = ulong.Parse(channelId);
    }

    private void OnAdminChannelIdChanged(string channelId)
    {
        if (string.IsNullOrEmpty(channelId))
        {
            _adminChannelId = null;
            return;
        }

        _adminChannelId = ulong.Parse(channelId);
    }

    private void OnAhelpChannelIdChanged(string channelId)
    {
        // SCM-start
        ulong? next = string.IsNullOrEmpty(channelId) ? null : ulong.Parse(channelId);
        if (next != _ahelpChannelId)
            ResetAhelpThreads();
        _ahelpChannelId = next;
        // SCM-end
    }

    private void OnDeadChatChannelIdChanged(string channelId)
    {
        if (string.IsNullOrEmpty(channelId))
        {
            _deadChatChannelId = null;
            return;
        }

        _deadChatChannelId = ulong.Parse(channelId);
    }

    private void OnMessageReceived(SocketMessage message)
    {
        if (message.Author.IsBot)
            return;

        var contents = message.Content.ReplaceLineEndings(" ");

        if (message.Channel.Id == _oocChannelId)
        {
            // Get Discord user info for better formatting
            _ = Task.Run(async () =>
            {
                var (displayName, _, _) = await _discordLink.GetDiscordUserInfoAsync(message.Author.Id);

                // Fallback to basic Discord username if lookup failed
                if (displayName == "Unknown")
                {
                    displayName = message.Author.GlobalName ?? message.Author.Username;
                }

                _taskManager.RunOnMainThread(() => _chatManager.SendHookOOC(displayName, contents));
            });
        }
        else if (message.Channel.Id == _adminChannelId)
        {
            // Get Discord user info for better formatting
            _ = Task.Run(async () =>
            {
                var (displayName, _, _) = await _discordLink.GetDiscordUserInfoAsync(message.Author.Id);

                // Fallback to basic Discord username if lookup failed
                if (displayName == "Unknown")
                {
                    displayName = message.Author.GlobalName ?? message.Author.Username;
                }

                _taskManager.RunOnMainThread(() => _chatManager.SendHookAdmin(displayName, contents));
            });
        }
        else if (message.Channel.Id == _deadChatChannelId)
        {
            // Get Discord user info for better formatting
            _ = Task.Run(async () =>
            {
                var (displayName, _, _) = await _discordLink.GetDiscordUserInfoAsync(message.Author.Id);

                // Fallback to basic Discord username if lookup failed
                if (displayName == "Unknown")
                {
                    displayName = message.Author.GlobalName ?? message.Author.Username;
                }

                _taskManager.RunOnMainThread(() => _chatManager.SendHookDead(displayName, contents));
            });
        }
        // SCM-start
        else if (message.Channel is SocketThreadChannel thread && thread.ParentChannel?.Id == _ahelpChannelId)
        {
            _taskManager.RunOnMainThread(() => _ = RelayAhelpReply(thread.Id, message.Author.Id, contents));
        }
    }

    private async Task RelayAhelpReply(ulong threadId, ulong authorId, string contents)
    {
        if (FindAhelpUser(threadId) is not { } userId)
            return;

        try
        {
            var (displayName, roleTitle, roleColor) = await _discordLink.GetDiscordUserInfoAsync(authorId);
            if (FindAhelpUser(threadId) != userId)
                return;

            var adminOnly = contents.StartsWith("ao:", StringComparison.OrdinalIgnoreCase);
            var text = adminOnly ? contents[3..].TrimStart() : contents;
            _chatManager.SendHookAhelp(userId, FormatDiscordAuthor(displayName, roleTitle, roleColor), text, adminOnly);
        }
        catch (Exception e)
        {
            _sawmill.Error($"AHelp Discord reply failed ({e.GetType().Name}).");
        }
    }

    internal NetUserId? FindAhelpUser(ulong threadId)
    {
        foreach (var (user, thread) in _ahelpThreads)
        {
            if (thread.Id == threadId)
                return user;
        }

        return null;
    }
    // SCM-end

    public async void SendMessage(string message, string author, ChatChannel channel)
    {
        var channelId = channel switch
        {
            ChatChannel.OOC => _oocChannelId,
            ChatChannel.AdminChat => _adminChannelId,
            ChatChannel.Dead => _deadChatChannelId,
            _ => throw new InvalidOperationException("Channel not linked to Discord."),
        };

        if (channelId == null)
        {
            // Configuration not set up. Ignore.
            return;
        }

        // Since we use AllowedMentions.None, we don't need to escape @ symbols
        // Only escape < and / to prevent unwanted formatting and embeds
        message = message.Replace("<", "\\<").Replace("/", "\\/");

        try
        {
            await _discordLink.SendMessageAsync(channelId.Value, $"**{channel.GetString()}**: `{author}`: {message}");
        }
        catch (Exception e)
        {
            _sawmill.Error($"Error while sending Discord message: {e}");
        }
    }

    // SCM-start
    /// <summary>
    /// Sends an ahelp message to Discord, creating a thread if necessary.
    /// </summary>
    public Task SendAhelpMessage(NetUserId userId, string playerName, string author, string message, bool adminOnly = false, int? roundId = null, string? characterName = null)
    {
        if (_ahelpChannelId is not { } channel)
            return Task.CompletedTask;

        var prefix = adminOnly ? "(Admin Only) " : "";
        var text = $"{prefix}`{author}`: {message}";
        return SendToAhelpThread(userId,
            () => _discordLink.CreateAhelpThreadAsync(channel, userId, playerName, text, roundId, characterName),
            id => _discordLink.SendThreadMessageAsync(id, text));
    }

    internal async Task SendToAhelpThread(NetUserId userId, Func<Task<ulong?>> create, Func<ulong, Task> send)
    {
        var thread = _ahelpThreads.GetOrNew(userId);

        // Queue before the first await so only one post can create the player's thread.
        var previous = thread.Tail;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        thread.Tail = done.Task;
        try
        {
            await previous;
            if (!_ahelpThreads.TryGetValue(userId, out var current) || current != thread)
                return;

            if (thread.Id is { } id)
                await send(id);
            else
                thread.Id = await create(); // The first message is part of the forum post.
        }
        finally
        {
            done.SetResult();
        }
    }

    internal void ResetAhelpThreads()
    {
        // Pending operations keep their old objects and cannot reconnect them to the new round.
        _ahelpThreads.Clear();
    }
    // SCM-end

    /// <summary>
    /// Closes an ahelp thread for a user.
    /// </summary>
    public void CloseAhelpThread(NetUserId userId)
    {
        _ahelpThreads.Remove(userId);
    }

    /// <summary>
    /// Formats a Discord author name with role title and color.
    /// </summary>
    private string FormatDiscordAuthor(string displayName, string? roleTitle, uint? roleColor)
    {
        // Add role title if available
        if (!string.IsNullOrEmpty(roleTitle))
        {
            // Add color formatting if available - escape square brackets to avoid markup conflicts
            if (roleColor.HasValue && roleColor.Value != 0)
            {
                var colorHex = $"#{roleColor.Value:X6}";
                return $"[color={colorHex}]\\[{roleTitle}\\] {displayName}[/color]";
            }
            else
            {
                return $"\\[{roleTitle}\\] {displayName}";
            }
        }

        // No role, just return the display name
        return displayName;
    }

    void IPostInjectInit.PostInject()
    {
        _sawmill = _logManager.GetSawmill("discord.chat");
    }
}
