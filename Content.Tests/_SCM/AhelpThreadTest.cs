using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Content.Server.Discord.DiscordLink;
using NUnit.Framework;
using Robust.Shared.Network;

namespace Content.Tests._SCM;

[TestFixture]
public sealed class AhelpThreadTest
{
    [Test]
    public async Task ConcurrentMessagesShareOneForumPost()
    {
        var link = new DiscordChatLink();
        var user = new NetUserId(Guid.NewGuid());
        var post = new TaskCompletionSource<ulong?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sent = new List<ulong>();
        var posts = 0;
        Task Send()
        {
            return link.SendToAhelpThread(user, () =>
            {
                posts++;
                return post.Task;
            }, id =>
            {
                sent.Add(id);
                return Task.CompletedTask;
            });
        }

        var first = Send();
        var next = Send();
        Assert.That(posts, Is.EqualTo(1));
        Assert.That(sent, Is.Empty);
        post.SetResult(42);
        await Task.WhenAll(first, next).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(posts, Is.EqualTo(1));
        Assert.That(sent, Is.EqualTo(new ulong[] { 42 }));
        Assert.That(link.FindAhelpUser(42), Is.EqualTo(user));
    }

    [Test]
    public async Task RoundResetDetachesPendingPostsAndQueuedReplies()
    {
        var link = new DiscordChatLink();
        var user = new NetUserId(Guid.NewGuid());
        var previous = new TaskCompletionSource<ulong?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = link.SendToAhelpThread(user, () => previous.Task, _ => throw new InvalidOperationException());
        var queued = link.SendToAhelpThread(user, () => throw new InvalidOperationException(), _ => throw new InvalidOperationException());

        link.ResetAhelpThreads();
        await link.SendToAhelpThread(user, () => Task.FromResult<ulong?>(20), _ => throw new InvalidOperationException())
            .WaitAsync(TimeSpan.FromSeconds(5));
        previous.SetResult(10);
        await Task.WhenAll(pending, queued).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.That(link.FindAhelpUser(10), Is.Null);
        Assert.That(link.FindAhelpUser(20), Is.EqualTo(user));
        link.ResetAhelpThreads();
        Assert.That(link.FindAhelpUser(20), Is.Null);
    }
}
