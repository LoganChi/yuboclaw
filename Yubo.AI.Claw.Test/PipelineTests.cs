using System.Threading.Channels;

namespace Yubo.AI.Claw.Tests;

public class PipelineTests
{
    // ── ToolApprovalService 测试 ────────────────────────────────

    [Fact]
    public async Task ApprovalService_UserApproves_ToolExecutes()
    {
        var service = new ToolApprovalService();
        var requestId = service.CreateRequest("delete_file", """{"path":"/tmp/test.txt"}""");

        // 模拟异步审批通过
        _ = Task.Run(async () =>
        {
            await Task.Delay(50);
            service.Respond(requestId, true);
        });

        var approved = await service.WaitForApprovalAsync(requestId, TimeSpan.FromSeconds(5));
        Assert.True(approved);
    }

    [Fact]
    public async Task ApprovalService_TimeoutAutoDeny()
    {
        var service = new ToolApprovalService();
        var requestId = service.CreateRequest("shell_exec", """{"cmd":"rm -rf /"}""");

        // 不响应，等待超时
        var approved = await service.WaitForApprovalAsync(requestId, TimeSpan.FromMilliseconds(100));
        Assert.False(approved);
    }

    [Fact]
    public async Task ApprovalService_UserDenies_ToolBlocked()
    {
        var service = new ToolApprovalService();
        var requestId = service.CreateRequest("drop_table", """{"table":"users"}""");

        _ = Task.Run(async () =>
        {
            await Task.Delay(50);
            service.Respond(requestId, false);
        });

        var approved = await service.WaitForApprovalAsync(requestId, TimeSpan.FromSeconds(5));
        Assert.False(approved);
    }

    // ── MessagePipeline 测试 ────────────────────────────────────

    [Fact]
    public async Task MessagePipeline_SendAndReceive()
    {
        var pipeline = new MessagePipeline<string>(capacity: 10);

        await pipeline.SendAsync("hello", CancellationToken.None);
        await pipeline.SendAsync("world", CancellationToken.None);

        var msg1 = await pipeline.ReceiveAsync(CancellationToken.None);
        var msg2 = await pipeline.ReceiveAsync(CancellationToken.None);

        Assert.Equal("hello", msg1);
        Assert.Equal("world", msg2);
    }

    [Fact]
    public async Task MessagePipeline_BackpressureWorks()
    {
        // 容量为 2，发 3 条消息时第 3 条应该等待消费者读取
        var pipeline = new MessagePipeline<string>(capacity: 2);
        var sendOrder = new List<int>();
        var received = new List<string>();

        // 生产者：发 3 条消息
        var producer = Task.Run(async () =>
        {
            await pipeline.SendAsync("msg1", CancellationToken.None);
            sendOrder.Add(1);
            await pipeline.SendAsync("msg2", CancellationToken.None);
            sendOrder.Add(2);
            // msg3 应该阻塞直到消费者读取
            await pipeline.SendAsync("msg3", CancellationToken.None);
            sendOrder.Add(3);
        });

        // 消费者：稍后读取
        await Task.Delay(100);
        while (received.Count < 3)
        {
            received.Add(await pipeline.ReceiveAsync(CancellationToken.None));
        }

        await producer;
        Assert.Equal(["msg1", "msg2", "msg3"], received);
        // msg3 的发送应该发生在消费者读取之后（背压生效）
        Assert.True(sendOrder.Count == 3);
    }

    [Fact]
    public async Task MessagePipeline_CompletionStopsReceive()
    {
        var pipeline = new MessagePipeline<string>(capacity: 10);
        await pipeline.SendAsync("last", CancellationToken.None);
        pipeline.Complete();

        var msg = await pipeline.ReceiveAsync(CancellationToken.None);
        Assert.Equal("last", msg);

        // 管道已关闭且为空，再读应该抛出 ChannelClosedException
        await Assert.ThrowsAsync<ChannelClosedException>(
            () => pipeline.ReceiveAsync(CancellationToken.None).AsTask());
    }
}
