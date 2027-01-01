using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using Content.Server.Administration;
using Content.Server.Administration.Systems;
using Content.Shared.Administration;
using Content.Shared.CCVar;
using Robust.Shared.Log;

namespace Content.IntegrationTests.Tests._SCM;

[TestFixture]
public sealed class AhelpWebhookTest
{
    [Test]
    public async Task FailuresAndDelayedResponsesDoNotBlockTheNextConversation()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var server = pair.Server;
        var relay = server.System<BwoinkSystem>();
        var user = pair.Player!.UserId;
        using var handler = new WebhookHandler();
        using var client = new HttpClient(handler);
        var delayed = new TaskCompletionSource<HttpResponseMessage>();
        var current = new TaskCompletionSource<HttpResponseMessage>();
        var latePost = new TaskCompletionSource<HttpResponseMessage>();

        void Send(string text)
        {
            relay.OnWebhookBwoinkTextMessage(
                new SharedBwoinkSystem.BwoinkTextMessage(user, user, text, adminOnly: true),
                new ServerApi.BwoinkActionBody { Guid = user.UserId, Username = "Test", Text = text, WebhookUpdate = true });
            relay.Update(0);
        }

        await server.WaitAssertion(() =>
        {
            var field = typeof(BwoinkSystem).GetField("_httpClient", BindingFlags.Instance | BindingFlags.NonPublic)!;
            ((HttpClient) field.GetValue(relay)!).Dispose();
            field.SetValue(relay, client);
            server.CfgMan.SetCVar(CCVars.DiscordAHelpWebhook, "https://example.invalid/ahelp");

            // Only the simulated rejected requests are expected to log errors.
            var failureLevel = pair.ServerLogHandler.FailureLevel;
            try
            {
                pair.ServerLogHandler.FailureLevel = LogLevel.Fatal;
                handler.Reply(HttpStatusCode.InternalServerError);
                Send("error");
                handler.Reply(HttpStatusCode.OK, "{}");
                Send("missing-id");
                handler.Replies.Enqueue(Task.FromException<HttpResponseMessage>(new TaskCanceledException()));
                Send("timeout");
            }
            finally
            {
                pair.ServerLogHandler.FailureLevel = failureLevel;
            }

            handler.Reply(HttpStatusCode.TooManyRequests);
            handler.Reply(HttpStatusCode.OK, """{"id":"10"}""");
            Send("accepted");
            Assert.That(handler.Requests, Has.Count.EqualTo(5));
            Assert.That(handler.Requests[4], Is.EqualTo(handler.Requests[3]));
            Assert.That(handler.Requests[4].Text, Does.Contain("accepted").And.Not.Contain("timeout"));

            handler.Replies.Enqueue(delayed.Task);
            Send("old-patch");
            Assert.That(handler.Requests[^1].Path, Is.EqualTo("/ahelp/messages/10"));
            Send("old-pending");
            relay.ResetRoundRelay();

            handler.Replies.Enqueue(current.Task);
            Send("new-round");
            var first = handler.Requests[^1];
            Assert.That(first.Method, Is.EqualTo(HttpMethod.Post));
            Assert.That(first.Text, Does.Contain("/1/2/10").And.Contain("new-round").And.Not.Contain("old-"));
            delayed.SetResult(new HttpResponseMessage(HttpStatusCode.OK));
        });

        await pair.RunTicksSync(3);
        await server.WaitAssertion(() =>
        {
            Send("new-pending");
            Assert.That(handler.Requests, Has.Count.EqualTo(7), "The old request must not unlock the new one.");
            handler.Reply(HttpStatusCode.OK);
            current.SetResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"id":"20"}""") });
        });
        await pair.RunTicksSync(3);
        await server.WaitAssertion(() =>
        {
            Assert.That(handler.Requests, Has.Count.EqualTo(8));
            var patch = handler.Requests[^1];
            Assert.That(patch.Method, Is.EqualTo(HttpMethod.Patch));
            Assert.That(patch.Path, Is.EqualTo("/ahelp/messages/20"));
            Assert.That(patch.Text, Does.Contain("new-round").And.Contain("new-pending").And.Not.Contain("old-"));
            // The very first POST in a round can still be waiting for its message ID at restart.
            relay.ResetRoundRelay();
            handler.Replies.Enqueue(latePost.Task);
            Send("unconfirmed");
            relay.ResetRoundRelay();
            handler.Reply(HttpStatusCode.OK, """{"id":"30"}""");
            Send("current");
            Assert.That(handler.Requests[^1].Text, Does.Not.Contain("unconfirmed").And.Not.Contain("/1/2/20"));
            latePost.SetResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"id":"40"}""") });
        });

        await pair.RunTicksSync(3);
        await server.WaitAssertion(() =>
        {
            handler.Reply(HttpStatusCode.OK);
            Send("follow-up");
            Assert.That(handler.Requests[^1].Path, Is.EqualTo("/ahelp/messages/30"));
            Assert.That(handler.Requests[^1].Text, Does.Contain("current").And.Contain("follow-up").And.Not.Contain("unconfirmed"));
            server.CfgMan.SetCVar(CCVars.DiscordAHelpWebhook, string.Empty);
        });
        await pair.CleanReturnAsync();
    }

    private sealed class WebhookHandler : HttpMessageHandler
    {
        public readonly Queue<Task<HttpResponseMessage>> Replies = new();
        public readonly List<(HttpMethod Method, string Path, string Text)> Requests = new();

        public void Reply(HttpStatusCode status, string body = "{}")
        {
            var response = new HttpResponseMessage(status) { Content = new StringContent(body) };
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.Zero);
            Replies.Enqueue(Task.FromResult(response));
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.Method == HttpMethod.Get)
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"guild_id":"1","channel_id":"2"}"""),
                };

            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var text = json.RootElement.GetProperty("embeds")[0].GetProperty("description").GetString();
            Requests.Add((request.Method, request.RequestUri!.AbsolutePath, text));
            return await Replies.Dequeue();
        }
    }
}
