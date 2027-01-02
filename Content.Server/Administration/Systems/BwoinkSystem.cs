using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading; // SCM
using System.Threading.Tasks;
using Content.Server.Administration.Managers;
using Content.Server.Afk;
using Content.Server.Database;
using Content.Server.Discord;
using Content.Server.Discord.DiscordLink;
using Content.Server.GameTicking;
using Content.Server.Players.RateLimiting;
using Content.Server.Preferences.Managers;
using Content.Shared.Administration;
using Content.Shared.CCVar;
using Content.Shared.GameTicking;
using Content.Shared.Mind;
using Content.Shared.Players.RateLimiting;
using JetBrains.Annotations;
using Robust.Server.Player;
using Robust.Shared;
using Robust.Shared.Configuration;
using Robust.Shared.Enums;
using Robust.Shared.Network;
using Robust.Shared.Player;
using Robust.Shared.Timing;
using Robust.Shared.Utility;

namespace Content.Server.Administration.Systems
{
    [UsedImplicitly]
    public sealed partial class BwoinkSystem : SharedBwoinkSystem
    {
        private const string RateLimitKey = "AdminHelp";

        [Dependency] private IPlayerManager _playerManager = default!;
        [Dependency] private IAdminManager _adminManager = default!;
        [Dependency] private IConfigurationManager _config = default!;
        [Dependency] private IGameTiming _timing = default!;
        [Dependency] private IPlayerLocator _playerLocator = default!;
        [Dependency] private GameTicker _gameTicker = default!;
        [Dependency] private SharedMindSystem _minds = default!;
        [Dependency] private IAfkManager _afkManager = default!;
        [Dependency] private IServerDbManager _dbManager = default!;
        [Dependency] private PlayerRateLimitManager _rateLimit = default!;
        [Dependency] private IServerPreferencesManager _preferencesManager = default!;
        [Dependency] private DiscordChatLink _discordChatLink = default!;

        [GeneratedRegex(@"^https://(?:(?:canary|ptb)\.)?discord\.com/api/webhooks/(\d+)/((?!.*/).*)$")]
        private static partial Regex DiscordRegex();

        private string _webhookUrl = string.Empty;
        private WebhookData? _webhookData;

        private string _onCallUrl = string.Empty;
        private WebhookData? _onCallData;

        private ISawmill _sawmill = default!;
        private readonly HttpClient _httpClient = new();

        private string _footerIconUrl = string.Empty;
        private string _avatarUrl = string.Empty;
        private string _serverName = string.Empty;

        private readonly Dictionary<NetUserId, DiscordRelayInteraction> _relayMessages = new();

        private readonly Dictionary<NetUserId, string> _oldMessageIds = new(); // SCM
        // SCM-start
        private CancellationTokenSource _roundLifetime = new();
        private CancellationTokenSource _webhookLifetime = new();
        // SCM-end
        private readonly Dictionary<NetUserId, Queue<DiscordRelayedData>> _messageQueues = new();
        private readonly HashSet<NetUserId> _processingChannels = new();
        private readonly Dictionary<NetUserId, (TimeSpan Timestamp, bool Typing)> _typingUpdateTimestamps = new();
        private string _overrideClientName = string.Empty;

        // Max embed description length is 4096, according to https://discord.com/developers/docs/resources/channel#embed-object-embed-limits
        // Keep small margin, just to be safe
        private const ushort DescriptionMax = 4000;

        // Maximum length a message can be before it is cut off
        // Should be shorter than DescriptionMax
        private const ushort MessageLengthCap = 3000;

        // Text to be used to cut off messages that are too long. Should be shorter than MessageLengthCap
        private const string TooLongText = "... **(too long)**";

        private int _maxAdditionalChars;
        private readonly Dictionary<NetUserId, DateTime> _activeConversations = new();

        // SCM-start
        private const int HistoryLimit = 500;
        private const int HistoryCharLimit = 128 * 1024;
        private readonly Queue<BwoinkTextMessage> _history = new();
        private readonly HashSet<ICommonSession> _historySent = new();
        private int _historyChars;
        // SCM-end

        public override void Initialize()
        {
            base.Initialize();
            _sawmill = IoCManager.Resolve<ILogManager>().GetSawmill("AHELP"); // SCM

            Subs.CVar(_config, CCVars.DiscordOnCallWebhook, OnCallChanged, true);

            Subs.CVar(_config, CCVars.DiscordAHelpWebhook, OnWebhookChanged, true);
            Subs.CVar(_config, CCVars.DiscordAHelpFooterIcon, OnFooterIconChanged, true);
            Subs.CVar(_config, CCVars.DiscordAHelpAvatar, OnAvatarChanged, true);
            Subs.CVar(_config, CVars.GameHostName, OnServerNameChanged, true);
            Subs.CVar(_config, CCVars.AdminAhelpOverrideClientName, OnOverrideChanged, true);

            var defaultParams = new AHelpMessageParams(
                string.Empty,
                string.Empty,
                true,
                _gameTicker.RoundDuration().ToString("hh\\:mm\\:ss"),
                _gameTicker.RunLevel,
                playedSound: false
            );
            _maxAdditionalChars = GenerateAHelpMessage(defaultParams).Message.Length;
            _playerManager.PlayerStatusChanged += OnPlayerStatusChanged;

            SubscribeNetworkEvent<BwoinkClientTypingUpdated>(OnClientTypingUpdated);
            // SCM-start
            _adminManager.OnPermsChanged += OnAdminPermsChanged;
            SubscribeLocalEvent<RoundRestartCleanupEvent>(_ =>
            {
                ResetRoundRelay();
                _activeConversations.Clear();
                _history.Clear();
                _historyChars = 0;
            });
            // SCM-end

        	_rateLimit.Register(
                RateLimitKey,
                new RateLimitRegistration(CCVars.AhelpRateLimitPeriod,
                    CCVars.AhelpRateLimitCount,
                    PlayerRateLimitedAction)
                );
        }

        // SCM-start
        public override void Shutdown()
        {
            _webhookLifetime.Cancel();
            _webhookLifetime.Dispose();
            _roundLifetime.Cancel();
            _roundLifetime.Dispose();
            _httpClient.Dispose();
            _adminManager.OnPermsChanged -= OnAdminPermsChanged;
            _playerManager.PlayerStatusChanged -= OnPlayerStatusChanged;
            base.Shutdown();
        }

        private void OnAdminPermsChanged(AdminPermsChangedEventArgs args)
        {
            var player = args.Player;
            // Admin data loads asynchronously after InGame. Deadmin keeps the same live chat.
            if (!_adminManager.HasAdminFlag(player, AdminFlags.Adminhelp, includeDeAdmin: true))
            {
                _historySent.Remove(player);
                return;
            }

            if (_adminManager.HasAdminFlag(player, AdminFlags.Adminhelp) && _historySent.Add(player) && _history.Count > 0)
                RaiseNetworkEvent(new BwoinkHistory(_history.ToArray()), player.Channel);
        }

        private void RememberMessage(BwoinkTextMessage message)
        {
            if (message.Text.Length > HistoryCharLimit)
                return;

            _history.Enqueue(message);
            _historyChars += message.Text.Length;
            while (_history.Count > HistoryLimit || _historyChars > HistoryCharLimit)
                _historyChars -= _history.Dequeue().Text.Length;
        }
        // SCM-end

        private async void OnCallChanged(string url)
        {
            // SCM-start
            _onCallUrl = url;
            _onCallData = null;
            if (string.IsNullOrEmpty(url))
                return;

            if (!DiscordRegex().IsMatch(url))
            {
                Log.Error("On call URL does not appear to be valid.");
                return;
            }

            var data = await GetWebhookData(url);
            if (url == _onCallUrl)
                _onCallData = data;
            // SCM-end
        }

        private void PlayerRateLimitedAction(ICommonSession obj)
        {
            RaiseNetworkEvent(
                new BwoinkTextMessage(obj.UserId, default, Loc.GetString("bwoink-system-rate-limited"), playSound: false),
                obj.Channel);
        }

        private void OnOverrideChanged(string obj)
        {
            _overrideClientName = obj;
        }

        private async void OnPlayerStatusChanged(object? sender, SessionStatusEventArgs e)
        {
            if (e.NewStatus == SessionStatus.Disconnected)
            {
                _historySent.Remove(e.Session); // SCM
                if (_activeConversations.TryGetValue(e.Session.UserId, out var lastMessageTime))
                {
                    var timeSinceLastMessage = DateTime.Now - lastMessageTime;
                    if (timeSinceLastMessage > TimeSpan.FromMinutes(5))
                    {
                        _activeConversations.Remove(e.Session.UserId);
                        return; // Do not send disconnect message if timeout exceeded
                    }
                }

                // SCM-start
                var round = _roundLifetime.Token;
                var ban = await _dbManager.GetServerBanAsync(null, e.Session.UserId, null, null);
                if (round.IsCancellationRequested)
                    return;
                // SCM-end
                if (ban != null)
                {
                    var banMessage = Loc.GetString("bwoink-system-player-banned", ("banReason", ban.Reason));
                    NotifyAdmins(e.Session, banMessage, PlayerStatusType.Banned);
                    _activeConversations.Remove(e.Session.UserId);
                    return;
                }
            }

            // Notify all admins if a player disconnects or reconnects
            var message = e.NewStatus switch
            {
                SessionStatus.Connected => Loc.GetString("bwoink-system-player-reconnecting"),
                SessionStatus.Disconnected => Loc.GetString("bwoink-system-player-disconnecting"),
                _ => null
            };

            if (message != null)
            {
                var statusType = e.NewStatus == SessionStatus.Connected
                    ? PlayerStatusType.Connected
                    : PlayerStatusType.Disconnected;
                NotifyAdmins(e.Session, message, statusType);
            }

            if (e.NewStatus != SessionStatus.InGame)
                return;

            RaiseNetworkEvent(new BwoinkDiscordRelayUpdated(!string.IsNullOrWhiteSpace(_webhookUrl)), e.Session);
        }

        private void NotifyAdmins(ICommonSession session, string message, PlayerStatusType statusType)
        {
            if (!_activeConversations.ContainsKey(session.UserId))
            {
                // If the user is not part of an active conversation, do not notify admins.
                return;
            }

            // Get the current timestamp
            var timestamp = DateTime.Now.ToString("HH:mm:ss");
            var roundTime = _gameTicker.RoundDuration().ToString("hh\\:mm\\:ss");

            // Determine the icon based on the status type
            string icon = statusType switch
            {
                PlayerStatusType.Connected => ":green_circle:",
                PlayerStatusType.Disconnected => ":red_circle:",
                PlayerStatusType.Banned => ":no_entry:",
                _ => ":question:"
            };

            // Create the message parameters for Discord
            var messageParams = new AHelpMessageParams(
                session.Name,
                message,
                true,
                roundTime,
                _gameTicker.RunLevel,
                playedSound: true,
                icon: icon
            );

            // Create the message for in-game with username
            var color = statusType switch
            {
                PlayerStatusType.Connected => Color.Green.ToHex(),
                PlayerStatusType.Disconnected => Color.Yellow.ToHex(),
                PlayerStatusType.Banned => Color.Orange.ToHex(),
                _ => Color.Gray.ToHex(),
            };
            var inGameMessage = $"[color={color}]{session.Name} {message}[/color]";

            var bwoinkMessage = new BwoinkTextMessage(
                userId: session.UserId,
                trueSender: SystemUserId,
                text: inGameMessage,
                sentAt: DateTime.Now,
                playSound: false
            );

            RememberMessage(bwoinkMessage); // SCM
            var admins = GetTargetAdmins();
            foreach (var admin in admins)
            {
                RaiseNetworkEvent(bwoinkMessage, admin);
            }

            // Enqueue the message for Discord relay
            if (_webhookUrl != string.Empty)
            {
                var queue = _messageQueues.GetOrNew(session.UserId);
                var escapedText = FormattedMessage.EscapeText(message);
                messageParams.Message = escapedText;
                var discordMessage = GenerateAHelpMessage(messageParams);
                queue.Enqueue(discordMessage);
            }

            // Send to Discord chat link (thread-based integration)
            _ = SendAhelpToChatLink(session.UserId, "System", $"{session.Name} {message}", true); // SCM
        }

        // SCM-start: no Task.Run, minds and _ahelpThreads must only be touched on the main thread
        private async Task SendAhelpToChatLink(NetUserId userId, string author, string text, bool adminOnly)
        {
            var round = _roundLifetime.Token;
            try
            {
                var roundId = _gameTicker.RoundId;
                var characterName = _minds.GetCharacterName(userId);
                var lookup = await _playerLocator.LookupIdAsync(userId, round);
                if (round.IsCancellationRequested)
                    return;

                var playerName = lookup?.Username ?? "Unknown";
                await _discordChatLink.SendAhelpMessage(userId, playerName, author, text, adminOnly, roundId, characterName);
            }
            catch (OperationCanceledException) when (round.IsCancellationRequested)
            {
            }
            catch (Exception e)
            {
                _sawmill.Error($"Error while relaying ahelp to Discord chat link: {e.GetType().Name}");
            }
        }

        // Reset on actual round cleanup, including a restart while already in the lobby.
        internal void ResetRoundRelay()
        {
            _roundLifetime.Cancel();
            _roundLifetime.Dispose();
            _roundLifetime = new CancellationTokenSource();
            _discordChatLink.ResetAhelpThreads();
            _oldMessageIds.Clear();
            foreach (var (user, interaction) in _relayMessages)
            {
                if (interaction.Id is { } id)
                    _oldMessageIds[user] = id;
            }

            ResetWebhook();
        }

        private void ResetWebhook()
        {
            _webhookLifetime.Cancel();
            _webhookLifetime.Dispose();
            _webhookLifetime = new CancellationTokenSource();
            _relayMessages.Clear();
            _messageQueues.Clear();
            _processingChannels.Clear();
        }
        // SCM-end

        private void OnClientTypingUpdated(BwoinkClientTypingUpdated msg, EntitySessionEventArgs args)
        {
            if (_typingUpdateTimestamps.TryGetValue(args.SenderSession.UserId, out var tuple) &&
                tuple.Typing == msg.Typing &&
                tuple.Timestamp + TimeSpan.FromSeconds(1) > _timing.RealTime)
            {
                return;
            }

            _typingUpdateTimestamps[args.SenderSession.UserId] = (_timing.RealTime, msg.Typing);

            // SCM-start
            if (msg.Channel != args.SenderSession.UserId && !CanReply(_adminManager.GetAdminData(args.SenderSession, includeDeAdmin: true), msg.Channel))
                return;

            var channel = msg.Channel;
            // SCM-end
            var update = new BwoinkPlayerTypingUpdated(channel, args.SenderSession.Name, msg.Typing);

            foreach (var admin in GetTargetAdmins())
            {
                if (admin.UserId == args.SenderSession.UserId)
                    continue;

                RaiseNetworkEvent(update, admin);
            }
        }

        private void OnServerNameChanged(string obj)
        {
            _serverName = obj;
        }

        private async void OnWebhookChanged(string url)
        {
            // SCM-start
            if (string.IsNullOrWhiteSpace(url))
                url = string.Empty;

            if (url != _webhookUrl)
            {
                ResetWebhook();
                _oldMessageIds.Clear();
                _webhookData = null;
                _webhookUrl = url;
            }

            RaiseNetworkEvent(new BwoinkDiscordRelayUpdated(url != string.Empty));
            if (url == string.Empty)
                return;

            // Frontier also supports custom relay URLs.
            var data = await GetWebhookData(url);
            if (url == _webhookUrl)
                _webhookData = data;
        }

        private async Task<WebhookData?> GetWebhookData(string url)
        {
            try
            {
                using var response = await _httpClient.GetAsync(url);
                response.EnsureSuccessStatusCode();
                return JsonSerializer.Deserialize<WebhookData>(await response.Content.ReadAsStringAsync());
            }
            catch (Exception e)
            {
                // A custom endpoint may not serve Discord metadata. Keep message delivery available.
                _sawmill.Warning($"AHelp webhook metadata unavailable ({e.GetType().Name}).");
                return null;
            }
        }
        // SCM-end

        private void OnFooterIconChanged(string url)
        {
            _footerIconUrl = url;
        }

        private void OnAvatarChanged(string url)
        {
            _avatarUrl = url;
        }

        // SCM-start
        private async Task ProcessQueue(NetUserId userId, Queue<DiscordRelayedData> messages, CancellationToken lifetime)
        {
            try
            {
                await SendBatch(userId, messages, lifetime);
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
            {
                // A new round or webhook now owns this channel.
            }
            catch (Exception e)
            {
                // An interrupted PATCH may already have reached Discord. Don't overwrite it with an older copy.
                if (!lifetime.IsCancellationRequested)
                {
                    _relayMessages.Remove(userId);
                    _sawmill.Error($"AHelp webhook failed ({e.GetType().Name}).");
                }
            }
            finally
            {
                if (!lifetime.IsCancellationRequested)
                    _processingChannels.Remove(userId);
            }
        }

        private async Task SendBatch(NetUserId userId, Queue<DiscordRelayedData> messages, CancellationToken lifetime)
        {
            // Whether an embed already exists for this player
            _relayMessages.TryGetValue(userId, out var previous);
            var existingEmbed = previous is null ? null : previous with { };

            // Whether the message will become too long after adding these new messages
            var tooLong = existingEmbed != null && existingEmbed.Description.Length +
                messages.Sum(msg => Math.Min(msg.Message.Length, MessageLengthCap) + 1) +
                (existingEmbed.LastRunLevel != _gameTicker.RunLevel ? 64 : 0) > DescriptionMax;

            // If there is no existing embed, or it is getting too long, we create a new embed
            if (existingEmbed == null || tooLong)
            {
                var lookup = await _playerLocator.LookupIdAsync(userId, lifetime);
                lifetime.ThrowIfCancellationRequested();

                if (lookup == null)
                {
                    _sawmill.Error("AHelp webhook could not resolve the player.");
                    return;
                }

                var linkToPrevious = string.Empty;

                // If we have all the data required, we can link to the embed of the previous round or embed that was too long
                if (_webhookData is { GuildId: { } guildId, ChannelId: { } channelId })
                {
                    if (tooLong && existingEmbed?.Id != null)
                    {
                        linkToPrevious =
                            $"**[Go to previous embed of this round](https://discord.com/channels/{guildId}/{channelId}/{existingEmbed.Id})**\n";
                    }
                    else if (_oldMessageIds.TryGetValue(userId, out var id) && !string.IsNullOrEmpty(id))
                    {
                        linkToPrevious =
                            $"**[Go to last round's conversation with this player](https://discord.com/channels/{guildId}/{channelId}/{id})**\n";
                    }
                }

                var characterName = _minds.GetCharacterName(userId);
                existingEmbed = new DiscordRelayInteraction()
                {
                    Id = null,
                    CharacterName = characterName,
                    Description = linkToPrevious,
                    Username = lookup.Username,
                    LastRunLevel = _gameTicker.RunLevel,
                };
            }
            // SCM-end

            // Previous message was in another RunLevel, so show that in the embed
            if (existingEmbed.LastRunLevel != _gameTicker.RunLevel) // SCM
            {
                existingEmbed.Description += _gameTicker.RunLevel switch
                {
                    GameRunLevel.PreRoundLobby => "\n\n:arrow_forward: _**Pre-round lobby started**_\n",
                    GameRunLevel.InRound => "\n\n:arrow_forward: _**Round started**_\n",
                    GameRunLevel.PostRound => "\n\n:stop_button: _**Post-round started**_\n",
                    _ => throw new ArgumentOutOfRangeException(nameof(_gameTicker.RunLevel),
                        $"{_gameTicker.RunLevel} was not matched."),
                };

                existingEmbed.LastRunLevel = _gameTicker.RunLevel;
            }

            // If last message of the new batch is SOS then relay it to on-call.
            // ... as long as it hasn't been relayed already.
            var discordMention = messages.Last();
            var onCallRelay = !discordMention.Receivers && !existingEmbed.OnCall;

            // Add available messages to the embed description
            while (messages.TryDequeue(out var message))
            {
                string text;

                // In case someone thinks they're funny
                if (message.Message.Length > MessageLengthCap)
                    text = message.Message[..(MessageLengthCap - TooLongText.Length)] + TooLongText;
                else
                    text = message.Message;

                existingEmbed.Description += $"\n{text}";
            }

            var payload = GeneratePayload(existingEmbed.Description,
                existingEmbed.Username,
                userId.UserId, // Frontier, this is used to identify the players in the webhook
                existingEmbed.CharacterName);

            // SCM-start
            var confirmedId = await SendWebhook(_webhookUrl, existingEmbed.Id, payload, lifetime);
            lifetime.ThrowIfCancellationRequested();
            if (confirmedId == null)
            {
                _relayMessages.Remove(userId);
                return;
            }

            // Only confirmed messages can be edited or linked from the next round.
            existingEmbed.Id = confirmedId;
            _relayMessages[userId] = existingEmbed;
            if (discordMention.Receivers)
                existingEmbed.OnCall = false;

            if (onCallRelay && _onCallData != null)
            {
                var roleMention = _config.GetCVar(CCVars.DiscordAhelpMention);

                if (!string.IsNullOrEmpty(roleMention))
                {
                    var message = new StringBuilder();
                    message.AppendLine($"<@&{roleMention}>");
                    message.AppendLine("Unanswered SOS");

                    // Need webhook data to get the correct link for that channel rather than on-call data.
                    if (_webhookData is { GuildId: { } guildId, ChannelId: { } channelId })
                    {
                        message.AppendLine(
                            $"**[Go to ahelp](https://discord.com/channels/{guildId}/{channelId}/{existingEmbed.Id})**");
                    }

                    payload = GeneratePayload(message.ToString(), existingEmbed.Username, userId, existingEmbed.CharacterName);

                    try
                    {
                        existingEmbed.OnCall = await SendWebhook(_onCallUrl, null, payload, lifetime) != null;
                    }
                    catch (Exception e) when (!lifetime.IsCancellationRequested)
                    {
                        _sawmill.Error($"AHelp on-call notification failed ({e.GetType().Name}).");
                    }
                }
            }
        }

        private async Task<string?> SendWebhook(string url, string? id, WebhookPayload payload, CancellationToken lifetime)
        {
            var json = JsonSerializer.Serialize(payload);
            for (var attempt = 0; ; attempt++)
            {
                using var body = new StringContent(json, Encoding.UTF8, "application/json");
                using var response = id == null
                    ? await _httpClient.PostAsync($"{url}?wait=true", body, lifetime)
                    : await _httpClient.PatchAsync($"{url}/messages/{id}", body, lifetime);
                lifetime.ThrowIfCancellationRequested();

                if (response.IsSuccessStatusCode)
                {
                    if (id != null)
                        return id;

                    var content = await response.Content.ReadAsStringAsync(lifetime);
                    var createdId = JsonNode.Parse(content)?["id"]?.ToString();
                    if (!string.IsNullOrWhiteSpace(createdId))
                        return createdId;

                    _sawmill.Error("AHelp webhook response did not contain a message ID.");
                    return null;
                }

                // Retry a rejected POST only on rate limiting. A 5xx or timeout may have created it.
                var retryable = (int) response.StatusCode == 429 || (id != null && (int) response.StatusCode >= 500);
                var retry = response.Headers.RetryAfter;
                var delay = retry?.Delta ?? retry?.Date - DateTimeOffset.UtcNow ?? TimeSpan.FromSeconds(attempt + 1);
                if (!retryable || attempt >= 2 || delay > TimeSpan.FromSeconds(30))
                {
                    _sawmill.Error($"AHelp webhook returned HTTP {(int) response.StatusCode}.");
                    return null;
                }

                await Task.Delay(delay > TimeSpan.Zero ? delay : TimeSpan.Zero, lifetime);
            }
        }
        // SCM-end

        private WebhookPayload GeneratePayload(string messages, string username, Guid userId, string? characterName = null) // Frontier: added Guid
        {
            // Add character name
            if (characterName != null)
                username += $" ({characterName})";

            // If no admins are online, set embed color to red. Otherwise green
            var color = GetNonAfkAdmins().Count > 0 ? 0x41F097 : 0xFF0000;

            // Limit server name to 1500 characters, in case someone tries to be a little funny
            var serverName = _serverName[..Math.Min(_serverName.Length, 1500)];

            var round = _gameTicker.RunLevel switch
            {
                GameRunLevel.PreRoundLobby => _gameTicker.RoundId == 0
                    ? "pre-round lobby after server restart" // first round after server restart has ID == 0
                    : $"pre-round lobby for round {_gameTicker.RoundId + 1}",
                GameRunLevel.InRound => $"round {_gameTicker.RoundId}",
                GameRunLevel.PostRound => $"post-round {_gameTicker.RoundId}",
                _ => throw new ArgumentOutOfRangeException(nameof(_gameTicker.RunLevel),
                    $"{_gameTicker.RunLevel} was not matched."),
            };

            return new WebhookPayload
            {
                Username = username,
                UserID = userId, // Frontier, this is used to identify the players in the webhook
                AvatarUrl = string.IsNullOrWhiteSpace(_avatarUrl) ? null : _avatarUrl,
                Embeds = new List<WebhookEmbed>
                {
                    new()
                    {
                        Description = messages,
                        Color = color,
                        Footer = new WebhookEmbedFooter
                        {
                            Text = $"{serverName} ({round})",
                            IconUrl = string.IsNullOrWhiteSpace(_footerIconUrl) ? null : _footerIconUrl
                        },
                    },
                },
            };
        }

        public override void Update(float frameTime)
        {
            base.Update(frameTime);

            // SCM-start
            if (_messageQueues.Count == 0)
                return;

            foreach (var userId in _messageQueues.Keys.ToArray())
            {
                if (!_processingChannels.Add(userId))
                    continue;

                // Leave excess messages in order for the next update. Reserve space for the previous embed link.
                var queue = _messageQueues[userId];
                var batch = new Queue<DiscordRelayedData>();
                var available = DescriptionMax - 256;
                while (queue.TryPeek(out var message))
                {
                    var size = Math.Min(message.Message.Length, MessageLengthCap) + 1;
                    if (size > available)
                        break;

                    available -= size;
                    batch.Enqueue(queue.Dequeue());
                }

                if (queue.Count == 0)
                    _messageQueues.Remove(userId);

                _ = ProcessQueue(userId, batch, _webhookLifetime.Token);
            }
            // SCM-end
        }

        // Frontier: webhook text messages
        public void OnWebhookBwoinkTextMessage(BwoinkTextMessage message, ServerApi.BwoinkActionBody body)
        {
            // Note for forks:
            // Create admin data with Adminhelp flag so Discord messages are treated as admin messages
            AdminData webhookAdminData = new()
            {
                Flags = AdminFlags.Adminhelp
            };

            // TODO: fix args
            OnBwoinkInternal(message, SystemUserId, webhookAdminData, body.Username, null, body.UserOnly, body.WebhookUpdate, true);
        }

        // SCM-start
        private bool CanReply(AdminData? admin, NetUserId channel)
        {
            return admin != null && admin.HasFlag(AdminFlags.Adminhelp, includeDeAdmin: true) &&
                   (admin.Active || _activeConversations.ContainsKey(channel));
        }
        // SCM-end

        protected override void OnBwoinkTextMessage(BwoinkTextMessage message, EntitySessionEventArgs eventArgs)
        {
            base.OnBwoinkTextMessage(message, eventArgs);

            var senderSession = eventArgs.SenderSession;

            // TODO: Sanitize text?
            // Confirm that this person is actually allowed to send a message here.
            var personalChannel = senderSession.UserId == message.UserId;
            // SCM-start
            var senderAdmin = _adminManager.GetAdminData(senderSession, includeDeAdmin: !personalChannel);
            if (!personalChannel && !CanReply(senderAdmin, message.UserId))
                return;

            if (senderAdmin?.HasFlag(AdminFlags.Adminhelp) != true &&
                (message.AdminOnly || !personalChannel && !message.PlaySound))
                return;
            // SCM-end

            if (_rateLimit.CountAction(eventArgs.SenderSession, RateLimitKey) != RateLimitStatus.Allowed)
                return;

            OnBwoinkInternal(message, eventArgs.SenderSession.UserId, senderAdmin, eventArgs.SenderSession.Name, eventArgs.SenderSession.Channel, false, true, false);
        }

        /// <summary>
        /// Sends a bwoink. Common to both internal messages (sent via the ahelp or admin interface) and webhook messages (sent through the webhook, e.g. via Discord)
        /// </summary>
        /// <param name="message">The message being sent.</param>
        /// <param name="senderId">The network GUID of the person sending the message.</param>
        /// <param name="senderAdmin">The admin privileges of the person sending the message.</param>
        /// <param name="senderName">The name of the person sending the message.</param>
        /// <param name="senderChannel">The channel to send a message to, e.g. in case of failure to send</param>
        /// <param name="sendWebhook">If true, message should be sent off through the webhook if possible</param>
        /// <param name="fromWebhook">Message originated from a webhook (e.g. Discord)</param>
        private void OnBwoinkInternal(BwoinkTextMessage message, NetUserId senderId, AdminData? senderAdmin, string senderName, INetChannel? senderChannel, bool userOnly, bool sendWebhook, bool fromWebhook)
        {
            _activeConversations[message.UserId] = DateTime.Now;

            var escapedText = FormattedMessage.EscapeText(message.Text);

            string bwoinkText;
            string adminPrefix = "";

            //Getting an administrator position
            if (_config.GetCVar(CCVars.AhelpAdminPrefix) && senderAdmin is not null && senderAdmin.Title is not null)
            {
                adminPrefix = $"[bold]\\[{senderAdmin.Title}\\][/bold] ";
            }

            if (senderAdmin is not null &&
                senderAdmin.Flags ==
                AdminFlags.Adminhelp) // Mentor. Not full admin. That's why it's colored differently.
            {
                bwoinkText = $"[color=purple]{adminPrefix}{senderName}[/color]";
            }
            else if (fromWebhook || senderAdmin?.HasFlag(AdminFlags.Adminhelp, includeDeAdmin: true) == true) // SCM
            {
                // For Discord messages, use the senderName as-is since it already contains formatting
                if (fromWebhook)
                {
                    bwoinkText = $"{adminPrefix}{senderName}";
                }
                else
                {
                    // Get the admin's OOC color from preferences if available
                    string colorHex = "#FF0000"; // Default red color
                    if (senderAdmin is not null)
                    {
                        var prefs = _preferencesManager.GetPreferences(senderId);
                        if (prefs != null)
                        {
                            colorHex = prefs.AdminOOCColor.ToHex();
                        }
                    }
                    bwoinkText = $"[color={colorHex}]{adminPrefix}{senderName}[/color]";
                }
            }
            else
            {
                bwoinkText = $"{senderName}";
            }

            bwoinkText = $"{(fromWebhook ? Loc.GetString("bwoink-message-discord") : "")}{(message.AdminOnly ? " " + Loc.GetString("bwoink-message-admin-only") : !message.PlaySound ? " " + Loc.GetString("bwoink-message-silent") : "")} {bwoinkText}: {escapedText}";

            var senderAHelpAdmin = senderAdmin?.HasFlag(AdminFlags.Adminhelp, includeDeAdmin: true) ?? false; // SCM
            // If it's not an admin / admin chooses to keep the sound and message is not an admin only message, then play it.
            var playSound = (!senderAHelpAdmin || message.PlaySound) && !message.AdminOnly;
            var msg = new BwoinkTextMessage(message.UserId, senderId, bwoinkText, playSound: playSound, adminOnly: message.AdminOnly);

            LogBwoink(msg);

            var admins = GetTargetAdmins();

            // Notify all admins
            if (!userOnly)
            {
                RememberMessage(msg); // SCM
                foreach (var channel in admins)
                {
                    RaiseNetworkEvent(msg, channel);
                }
            }

            string adminPrefixWebhook = "";

            if (_config.GetCVar(CCVars.AhelpAdminPrefixWebhook) && senderAdmin is not null && senderAdmin.Title is not null)
            {
                adminPrefixWebhook = $"[bold]\\[{senderAdmin.Title}\\][/bold] ";
            }

            // Notify player
            if (_playerManager.TryGetSessionById(message.UserId, out var session) && !message.AdminOnly)
            {
                if (userOnly || !admins.Contains(session.Channel)) // SCM
                {
                    // If _overrideClientName is set, we generate a new message with the override name. The admins name will still be the original name for the webhooks.
                    if (_overrideClientName != string.Empty)
                    {
                        string overrideMsgText;
                        // Doing the same thing as above, but with the override name. Theres probably a better way to do this.
                        if (senderAdmin is not null &&
                            senderAdmin.Flags ==
                            AdminFlags.Adminhelp) // Mentor. Not full admin. That's why it's colored differently.
                        {
                            overrideMsgText = $"[color=purple]{adminPrefixWebhook}{_overrideClientName}[/color]";
                        }
                        else if (senderAdmin?.HasFlag(AdminFlags.Adminhelp, includeDeAdmin: true) == true) // SCM
                        {
                            overrideMsgText = $"[color=red]{adminPrefixWebhook}{_overrideClientName}[/color]";
                        }
                        else
                        {
                            overrideMsgText = $"{senderName}"; // Not an admin, name is not overridden.
                        }

                        if (fromWebhook)
                            overrideMsgText = $"(DC) {overrideMsgText}";

                        overrideMsgText = $"{(message.PlaySound ? "" : "(S) ")}{overrideMsgText}: {escapedText}";

                        RaiseNetworkEvent(new BwoinkTextMessage(message.UserId,
                                senderId,
                                overrideMsgText,
                                playSound: playSound),
                            session.Channel);
                    }
                    else
                        RaiseNetworkEvent(msg, session.Channel);
                }
            }

            var sendsWebhook = _webhookUrl != string.Empty;
            if (sendsWebhook && sendWebhook)
            {
                var str = message.Text;
                var unameLength = senderName.Length;

                if (unameLength + str.Length + _maxAdditionalChars > DescriptionMax)
                {
                    str = str[..(DescriptionMax - _maxAdditionalChars - unameLength)];
                }

                var nonAfkAdmins = GetNonAfkAdmins();
                var messageParams = new AHelpMessageParams(
                    senderName,
                    str,
                    senderId != message.UserId,
                    _gameTicker.RoundDuration().ToString("hh\\:mm\\:ss"),
                    _gameTicker.RunLevel,
                    playedSound: playSound,
                    isDiscord: fromWebhook,
                    adminOnly: message.AdminOnly,
                    noReceivers: nonAfkAdmins.Count == 0
                );
                _messageQueues.GetOrNew(msg.UserId).Enqueue(GenerateAHelpMessage(messageParams)); // SCM
            }

            // Send to Discord chat link (thread-based integration)
            if (sendWebhook && !fromWebhook)
            {
                _ = SendAhelpToChatLink(message.UserId, senderName, message.Text, message.AdminOnly); // SCM
            }

            if (admins.Count != 0 || sendsWebhook)
                return;

            // No admin online, let the player know
            if (senderChannel != null)
            {
                var systemText = Loc.GetString("bwoink-system-starmute-message-no-other-users");
                var starMuteMsg = new BwoinkTextMessage(message.UserId, SystemUserId, systemText);
                RaiseNetworkEvent(starMuteMsg, senderChannel);
            }
        }
        // End Frontier: webhook text messages

        private IList<INetChannel> GetNonAfkAdmins()
        {
            return _adminManager.ActiveAdmins
                .Where(p => (_adminManager.GetAdminData(p)?.HasFlag(AdminFlags.Adminhelp) ?? false) &&
                            !_afkManager.IsAfk(p))
                .Select(p => p.Channel)
                .ToList();
        }

        private IList<INetChannel> GetTargetAdmins()
        {
            // SCM-start
            return _adminManager.AllAdmins
                .Where(p => _adminManager.HasAdminFlag(p, AdminFlags.Adminhelp, includeDeAdmin: true))
                // SCM-end
                .Select(p => p.Channel)
                .ToList();
        }

        private DiscordRelayedData GenerateAHelpMessage(AHelpMessageParams parameters)
        {
            var stringbuilder = new StringBuilder();

            if (parameters.Icon != null)
                stringbuilder.Append(parameters.Icon);
            else if (parameters.IsAdmin)
                stringbuilder.Append(":outbox_tray:");
            else if (parameters.NoReceivers)
                stringbuilder.Append(":sos:");
            else
                stringbuilder.Append(":inbox_tray:");

            if (parameters.RoundTime != string.Empty && parameters.RoundState == GameRunLevel.InRound)
                stringbuilder.Append($" **{parameters.RoundTime}**");
            if (!parameters.PlayedSound)
                stringbuilder.Append($" **{(parameters.AdminOnly ? Loc.GetString("bwoink-message-admin-only") : Loc.GetString("bwoink-message-silent"))}**");
            if (parameters.IsDiscord) // Frontier - Discord Indicator
                stringbuilder.Append($" **{Loc.GetString("bwoink-message-discord")}**"); // Frontier - Discord Indicator
            if (parameters.Icon == null)
                stringbuilder.Append($" **{parameters.Username}:** ");
            else
                stringbuilder.Append($" **{parameters.Username}** ");
            stringbuilder.Append(parameters.Message);

            return new DiscordRelayedData()
            {
                Receivers = !parameters.NoReceivers,
                Message = stringbuilder.ToString(),
            };
        }

        private record struct DiscordRelayedData
        {
            /// <summary>
            /// Was anyone online to receive it.
            /// </summary>
            public bool Receivers;

            /// <summary>
            /// What's the payload to send to discord.
            /// </summary>
            public string Message;
        }

        /// <summary>
        ///  Class specifically for holding information regarding existing Discord embeds
        /// </summary>
        private sealed record DiscordRelayInteraction // SCM
        {
            public string? Id;

            public string Username = String.Empty;

            public string? CharacterName;

            /// <summary>
            /// Contents for the discord message.
            /// </summary>
            public string Description = string.Empty;

            /// <summary>
            /// Run level of the last interaction. If different we'll link to the last Id.
            /// </summary>
            public GameRunLevel LastRunLevel;

            /// <summary>
            /// Did we relay this interaction to OnCall previously.
            /// </summary>
            public bool OnCall;
        }
    }

    public sealed class AHelpMessageParams
    {
        public string Username { get; set; }
        public string Message { get; set; }
        public bool IsAdmin { get; set; }
        public string RoundTime { get; set; }
        public GameRunLevel RoundState { get; set; }
        public bool PlayedSound { get; set; }
        public readonly bool AdminOnly;
        public bool NoReceivers { get; set; }
        public bool IsDiscord { get; set; } // Frontier
        public string? Icon { get; set; }

        public AHelpMessageParams(
            string username,
            string message,
            bool isAdmin,
            string roundTime,
            GameRunLevel roundState,
            bool playedSound,
            bool isDiscord = false, // Frontier
            bool adminOnly = false,
            bool noReceivers = false,
            string? icon = null)
        {
            Username = username;
            Message = message;
            IsAdmin = isAdmin;
            RoundTime = roundTime;
            RoundState = roundState;
            IsDiscord = isDiscord; // Frontier
            PlayedSound = playedSound;
            AdminOnly = adminOnly;
            NoReceivers = noReceivers;
            Icon = icon;
        }
    }

    public enum PlayerStatusType
    {
        Connected,
        Disconnected,
        Banned,
    }
}
