using SqlServerWorkspace.Data;
using SqlServerWorkspace.Enums;

namespace SqlServerWorkspace.Tests.Unit
{
	/// <summary>
	/// 개체 이름 캐시. DB 대신 Cache.Loader를 바꿔 끼워 조회 횟수와 순서를 확인한다.
	/// </summary>
	public class CacheTests : IDisposable
	{
		private readonly SqlManager connection = new(AuthenticationType.WindowsAuthentication, "srv") { Id = $"cache_{Guid.NewGuid():N}" };
		private readonly SqlManager manager;
		private int loads;

		public CacheTests()
		{
			manager = connection.ForDatabase("db");
			// 앞선 테스트가 남긴 백그라운드 미리 읽기가 있을 수 있으므로 이 테스트의 연결만 가짜로 읽는다.
			Cache.Loader = x =>
			{
				if (x.Id != connection.Id)
				{
					return Cache.DefaultLoader(x);
				}

				var count = Interlocked.Increment(ref loads);
				return new ObjectNames { Tables = [$"t{count}"], Procedures = ["p"] };
			};
		}

		public void Dispose()
		{
			Cache.Loader = Cache.DefaultLoader;
			Cache.InvalidateConnection(connection.Id);
		}

		/// <summary>
		/// 풀어 줄 때까지 멈춰 있는 조회(느린 서버 흉내).
		/// </summary>
		private (ManualResetEventSlim Started, ManualResetEventSlim Release) BlockLoader()
		{
			var started = new ManualResetEventSlim();
			var release = new ManualResetEventSlim();
			var inner = Cache.Loader;
			Cache.Loader = x =>
			{
				if (x.Id == connection.Id)
				{
					started.Set();
					release.Wait(TimeSpan.FromSeconds(10));
				}
				return inner(x);
			};
			return (started, release);
		}

		[Fact]
		public void LoadsOncePerDatabase()
		{
			Assert.Equal(["t1"], Cache.GetObjectNames(manager).Tables);
			Assert.Same(Cache.GetObjectNames(manager), Cache.GetObjectNames(manager));
			Assert.Equal(1, loads);

			Assert.Equal(["t2"], Cache.GetObjectNames(connection.ForDatabase("other")).Tables);
			Assert.Equal(2, loads);
		}

		[Fact]
		public void Update_ReplacesOnlyThatKindWithoutReloading()
		{
			Cache.GetObjectNames(manager);

			Cache.Update(manager, TreeNodeType.TableNode, ["fresh"]);

			var names = Cache.GetObjectNames(manager);
			Assert.Equal(["fresh"], names.Tables);
			Assert.Equal(["p"], names.Procedures);
			// 예전에는 목록 하나를 펼칠 때마다 캐시 전체를 버려 다음 조회에서 네 종류를 다시 읽었다.
			Assert.Equal(1, loads);
		}

		[Fact]
		public void Update_WithoutCache_DoesNotCreateOne()
		{
			Cache.Update(manager, TreeNodeType.TableNode, ["fresh"]);

			Assert.False(Cache.Contains(manager));
			Assert.Equal(["t1"], Cache.GetObjectNames(manager).Tables);
		}

		[Fact]
		public void Invalidate_ReloadsNextTime()
		{
			Cache.GetObjectNames(manager);

			Cache.Invalidate(manager);

			Assert.False(Cache.Contains(manager));
			Assert.Equal(["t2"], Cache.GetObjectNames(manager).Tables);
		}

		[Fact]
		public async Task InvalidateDuringLoad_DiscardsTheStaleResult()
		{
			var (started, release) = BlockLoader();
			var load = Task.Run(() => Cache.GetObjectNames(manager));
			Assert.True(started.Wait(TimeSpan.FromSeconds(10)));

			// 읽는 도중에 새로고침했다. 예전에는 늦게 끝난 조회가 새로고침 전 목록을 캐시에 다시 넣었다.
			Cache.Invalidate(manager);
			release.Set();
			await load;

			Assert.False(Cache.Contains(manager));
			Assert.Equal(["t2"], Cache.GetObjectNames(manager).Tables);
		}

		[Fact]
		public async Task UpdateDuringLoad_DiscardsTheStaleResult()
		{
			var (started, release) = BlockLoader();
			var load = Task.Run(() => Cache.GetObjectNames(manager));
			Assert.True(started.Wait(TimeSpan.FromSeconds(10)));

			// 진행 중인 조회는 방금 트리에서 읽은 목록보다 옛것일 수 있다.
			Cache.Update(manager, TreeNodeType.TableNode, ["fresh"]);
			release.Set();
			await load;

			Assert.False(Cache.Contains(manager));
		}

		[Fact]
		public async Task InvalidateConnectionDuringLoad_DiscardsTheStaleResult()
		{
			var (started, release) = BlockLoader();
			var load = Task.Run(() => Cache.GetObjectNames(manager));
			Assert.True(started.Wait(TimeSpan.FromSeconds(10)));

			Cache.InvalidateConnection(connection.Id);
			release.Set();
			await load;

			Assert.False(Cache.Contains(manager));
		}

		[Fact]
		public async Task ConcurrentLoads_QueryOnce()
		{
			var (started, release) = BlockLoader();
			var first = Task.Run(() => Cache.GetObjectNames(manager));
			Assert.True(started.Wait(TimeSpan.FromSeconds(10)));
			var second = Task.Run(() => Cache.GetObjectNames(manager));

			release.Set();

			Assert.Same(await first, await second);
			Assert.Equal(1, loads);
		}

		[Fact]
		public async Task Prefetch_FillsTheCacheInTheBackground()
		{
			await Cache.Prefetch(manager);

			Assert.True(Cache.Contains(manager));
			Assert.True(Cache.Prefetch(manager).IsCompleted);
			Assert.Equal(1, loads);
		}

		[Fact]
		public async Task Prefetch_IgnoresErrors()
		{
			Cache.Loader = x => x.Id == connection.Id ? throw new InvalidOperationException("서버 없음") : Cache.DefaultLoader(x);

			await Cache.Prefetch(manager);

			Assert.False(Cache.Contains(manager));
		}

		[Fact]
		public void Index_FindsSameNameAcrossSchemasAndKinds()
		{
			var names = new ObjectNames
			{
				Tables = ["orders", "sales.orders", "[odd.name]"],
				Views = ["hr.orders"],
				Procedures = ["usp_x"]
			};

			Assert.True(names.Index.TryGet("ORDERS", out var entries));
			Assert.Equal(
				[(TreeNodeType.TableNode, "dbo", "orders"), (TreeNodeType.TableNode, "sales", "sales.orders"), (TreeNodeType.ViewNode, "hr", "hr.orders")],
				entries.Select(x => (x.Type, x.Schema, x.DisplayName)));

			Assert.True(names.Index.TryGet("odd.name", out var odd));
			Assert.Equal("[odd.name]", odd.Single().DisplayName);
			Assert.False(names.Index.TryGet("nope", out _));
			Assert.Same(names.Index, names.Index);
		}

		[Fact]
		public void With_ReplacesOneKind()
		{
			var names = new ObjectNames { Tables = ["t"], Views = ["v"], Functions = ["f"], Procedures = ["p"] };

			var changed = names.With(TreeNodeType.FunctionNode, ["f2"]);

			Assert.Equal(["f2"], changed.Get(TreeNodeType.FunctionNode));
			Assert.Equal(["t"], changed.Get(TreeNodeType.TableNode));
			Assert.Equal(["v"], changed.Get(TreeNodeType.ViewNode));
			Assert.Equal(["p"], changed.Get(TreeNodeType.ProcedureNode));
			Assert.Empty(changed.Get(TreeNodeType.DatabaseNode));
			Assert.Equal(["f"], names.Functions);
		}
	}
}
