using LightSourceMonitor.Helpers;
using Xunit;

namespace LightSourceMonitor.Tests.Domain;

public class AsyncHelperTests
{
    [Fact]
    public void SafeInvoke_NullHandler_DoesNotThrow()
    {
        Action<int>? handler = null;

        handler.SafeInvoke(42, "TestEvent");
    }

    [Fact]
    public void SafeInvoke_SubscriberException_DoesNotPropagate()
    {
        Action<int>? handler = null;
        var secondCalled = false;
        handler += _ => throw new InvalidOperationException("subscriber failure");
        handler += _ => secondCalled = true;

        handler.SafeInvoke(42, "TestEvent");

        Assert.True(secondCalled);
    }

    [Fact]
    public void SafeInvoke_PassesArgumentToSubscribers()
    {
        Action<string>? handler = null;
        var received = new List<string>();
        handler += received.Add;

        handler.SafeInvoke("payload", "TestEvent");

        Assert.Equal(["payload"], received);
    }
}
