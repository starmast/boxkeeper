using Boxkeeper.Panel.Connections;
using Microsoft.Extensions.Logging.Abstractions;

namespace Boxkeeper.Panel.Tests;

public sealed class LocalPowerTests
{
	/// <summary>A program that ends at once, without an error.</summary>
	private static string Brief => OperatingSystem.IsWindows() ? Path.Combine(Environment.SystemDirectory, "hostname.exe") : "/bin/true";

	/// <summary>
	/// The panel asks all the time whether a server is running, also in the moment in which it stops. That once made the two wait for each other for good.
	/// </summary>
	[Fact]
	public async Task Asking_while_the_server_stops_never_gets_stuck()
	{
		var rounds = 0;
		var work = Task.Run(async () =>
		{
			await using var power = new LocalPower(() => Brief, () => [], NullLogger.Instance);
			for (; rounds < 200; rounds++)
			{
				await power.StartAsync(CancellationToken.None);
				await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => { while (power.IsRunning) { } })));
				Assert.NotNull(power.StoppedAt); // Whoever sees that it stopped can also see when.
			}
		});
		await Task.WhenAny(work, Task.Delay(TimeSpan.FromSeconds(60)));
		Assert.True(work.IsCompleted, $"It got stuck in round {rounds}.");
		await work;
	}

	/// <summary>A game server runs what others wrote, so it doesn't get the password of the panel's database.</summary>
	[Fact]
	public void Started_programs_do_not_get_the_address_of_the_database()
	{
		// The panels in the other tests don't look at these two, unless they are to copy something.
		string[] secret = ["BOXKEEPER_CopyFromPassword", "BOXKEEPER_COPYFROMPASSWORD"];
		foreach (var name in secret) Environment.SetEnvironmentVariable(name, "hunter2");
		Environment.SetEnvironmentVariable("BOXKEEPER_TEST_OTHER", "stays");
		var start = LocalConnection.Starting(Brief);
		Assert.DoesNotContain(start.Environment, e => e.Value == "hunter2" || e.Key.StartsWith("BOXKEEPER_Database", StringComparison.OrdinalIgnoreCase));
		Assert.Equal("stays", start.Environment["BOXKEEPER_TEST_OTHER"]);
	}

	[Fact]
	public async Task Knows_how_much_the_server_uses()
	{
		if (OperatingSystem.IsWindows()) return; // Nothing on every computer that is busy for a moment and then waits for "quit".
		await using var power = new LocalPower(() => "/bin/sh", () => ["-c", "i=0; while [ $i -lt 300000 ]; do i=$((i+1)); done; echo done; read line"], NullLogger.Instance);
		var isDone = new TaskCompletionSource();
		power.Line += _ => isDone.TrySetResult();
		Assert.Null(power.Measure());
		await power.StartAsync(CancellationToken.None);
		await isDone.Task.WaitAsync(TimeSpan.FromSeconds(30));

		var busy = power.Measure()!;
		Assert.InRange(busy.Cpu, 20, 110);
		Assert.InRange(busy.Memory, 100_000, 100_000_000);
		await Task.Delay(300);
		Assert.InRange(power.Measure()!.Cpu, 0, 10);
		await power.StopAsync(CancellationToken.None);
		Assert.Null(power.Measure());
	}

	[Fact]
	public async Task A_server_can_start_again_right_after_it_was_stopped()
	{
		await using var power = new LocalPower(() => Brief, () => [], NullLogger.Instance);
		for (var i = 0; i < 50; i++)
		{
			await power.StartAsync(CancellationToken.None);
			var started = power.StartedAt;
			await power.StopAsync(CancellationToken.None);
			Assert.False(power.IsRunning);
			await power.StartAsync(CancellationToken.None);
			Assert.NotEqual(started, power.StartedAt);
			await power.StopAsync(CancellationToken.None);
		}
	}
}
