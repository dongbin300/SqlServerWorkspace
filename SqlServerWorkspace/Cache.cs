using SqlServerWorkspace.Data;
using SqlServerWorkspace.Enums;

using System.Collections.Concurrent;

namespace SqlServerWorkspace
{
	/// <summary>
	/// 한 데이터베이스의 객체 이름 목록. 이름은 트리와 같은 표시 이름(dbo는 생략, 그 외는 schema.name)이다.
	/// </summary>
	public class ObjectNames
	{
		public IReadOnlyList<string> Tables { get; init; } = [];
		public IReadOnlyList<string> Views { get; init; } = [];
		public IReadOnlyList<string> Functions { get; init; } = [];
		public IReadOnlyList<string> Procedures { get; init; } = [];

		private ObjectNameIndex? index;

		/// <summary>
		/// 이름(스키마 제외) → 개체. 참조 분석이 본문의 식별자로 바로 찾는다. 처음 쓸 때 한 번 만든다.
		/// 예전에는 분석할 때마다 개체 이름 수만 개를 하나씩 해석해 비교했다.
		/// </summary>
		internal ObjectNameIndex Index => LazyInitializer.EnsureInitialized(ref index, () => new ObjectNameIndex(this));

		public IReadOnlyList<string> Get(TreeNodeType type) => type switch
		{
			TreeNodeType.TableNode => Tables,
			TreeNodeType.ViewNode => Views,
			TreeNodeType.FunctionNode => Functions,
			TreeNodeType.ProcedureNode => Procedures,
			_ => []
		};

		/// <summary>
		/// 한 종류의 목록만 바꾼 사본.
		/// </summary>
		public ObjectNames With(TreeNodeType type, IReadOnlyList<string> names) => new()
		{
			Tables = type == TreeNodeType.TableNode ? names : Tables,
			Views = type == TreeNodeType.ViewNode ? names : Views,
			Functions = type == TreeNodeType.FunctionNode ? names : Functions,
			Procedures = type == TreeNodeType.ProcedureNode ? names : Procedures
		};
	}

	/// <summary>
	/// 개체 이름 색인. 같은 이름이 여러 스키마/종류에 있을 수 있다.
	/// </summary>
	internal sealed class ObjectNameIndex
	{
		/// <param name="Position">원래 목록 안의 순서(결과를 목록 순서대로 돌려주기 위해)</param>
		internal readonly record struct Entry(TreeNodeType Type, int Position, string Schema, string Name, string DisplayName);

		private readonly Dictionary<string, List<Entry>> byName = new(StringComparer.OrdinalIgnoreCase);

		public ObjectNameIndex(ObjectNames names)
		{
			Add(names.Tables, TreeNodeType.TableNode);
			Add(names.Views, TreeNodeType.ViewNode);
			Add(names.Functions, TreeNodeType.FunctionNode);
			Add(names.Procedures, TreeNodeType.ProcedureNode);
		}

		private void Add(IReadOnlyList<string> displayNames, TreeNodeType type)
		{
			for (int i = 0; i < displayNames.Count; i++)
			{
				var name = SqlObjectName.FromDisplayName(displayNames[i]);
				if (!byName.TryGetValue(name.Name, out var entries))
				{
					entries = [];
					byName[name.Name] = entries;
				}
				entries.Add(new Entry(type, i, name.Schema, name.Name, displayNames[i]));
			}
		}

		public bool TryGet(string name, out List<Entry> entries) => byName.TryGetValue(name, out entries!);
	}

	public static class Cache
	{
		// 트리 로딩과 탭 초기화가 백그라운드 스레드에서도 조회하므로 스레드 안전한 사전을 쓴다.
		// 값은 읽기 시작할 때의 세대와 함께 둔다. Invalidate가 세대를 올리므로, 읽는 도중에 새로고침했으면 그 결과는 옛것으로 보고 쓰지 않는다.
		// 예전에는 백그라운드 조회가 새로고침보다 늦게 끝나면 새로고침 전 목록이 캐시에 다시 들어앉았다.
		private static readonly ConcurrentDictionary<string, (int Generation, ObjectNames Names)> objectNameCache = new(StringComparer.OrdinalIgnoreCase);
		private static readonly ConcurrentDictionary<string, int> generations = new(StringComparer.OrdinalIgnoreCase);
		private static readonly ConcurrentDictionary<string, object> loadLocks = new(StringComparer.OrdinalIgnoreCase);

		/// <summary>
		/// 목록을 읽는 함수. 테스트가 DB 없이, 또는 느린 조회를 흉내 내려고 바꾼다.
		/// </summary>
		internal static Func<SqlManager, ObjectNames> Loader { get; set; } = DefaultLoader;

		internal static ObjectNames DefaultLoader(SqlManager manager) => manager.SelectAllObjectNames();

		/// <summary>
		/// 탭을 하나 열 때마다 테이블/프로시저/함수 목록을 새로 조회하면 왕복이 계속 쌓인다.
		/// (연결, 데이터베이스) 단위로 캐시하고, 명시적으로 Refresh 할 때만 버린다. 없으면 한 번의 조회로 네 종류를 모두 읽는다.
		/// manager는 ForDatabase()로 DB가 정해진 사본이어야 한다.
		/// </summary>
		public static ObjectNames GetObjectNames(SqlManager manager)
		{
			var key = GetKey(manager);

			if (TryGetCurrent(key, out var cached))
			{
				return cached;
			}

			// 미리 읽기와 탭 열기가 동시에 오면 한 번만 조회하고 나머지는 그 결과를 쓴다.
			lock (loadLocks.GetOrAdd(key, _ => new object()))
			{
				if (TryGetCurrent(key, out cached))
				{
					return cached;
				}

				var generation = generations.GetValueOrDefault(key);
				var objectNames = Loader(manager);
				objectNameCache[key] = (generation, objectNames);
				return objectNames;
			}
		}

		private static bool TryGetCurrent(string key, out ObjectNames names)
		{
			if (objectNameCache.TryGetValue(key, out var entry) && entry.Generation == generations.GetValueOrDefault(key))
			{
				names = entry.Names;
				return true;
			}

			names = null!;
			return false;
		}

		/// <summary>
		/// 캐시에 지금 쓸 수 있는 목록이 있는지(조회하지 않는다).
		/// </summary>
		public static bool Contains(SqlManager manager) => TryGetCurrent(GetKey(manager), out _);

		/// <summary>
		/// 이름 캐시와 참조 분석 색인을 백그라운드에서 미리 만든다(목록을 펼쳤을 때).
		/// 예전에는 처음 프로시저를 펼치거나 탭을 열 때 개체 이름 수만 개를 그 자리에서 읽어 기다렸다.
		/// </summary>
		public static Task Prefetch(SqlManager manager)
		{
			if (Contains(manager))
			{
				return Task.CompletedTask;
			}

			return Task.Run(() =>
			{
				try
				{
					_ = GetObjectNames(manager).Index;
				}
				catch (Exception ex)
				{
					// 미리 읽기는 실패해도 된다. 필요할 때 다시 읽는다.
					System.Diagnostics.Debug.WriteLine($"이름 캐시 미리 읽기 실패: {ex.Message}");
				}
			});
		}

		/// <summary>
		/// 트리에서 목록 하나를 새로 읽었으면 캐시의 그 종류만 바꾼다.
		/// 예전에는 목록을 펼치거나 새로고침할 때마다 캐시 전체를 버려, 바로 다음에 프로시저를 펼치거나 탭을 열면 네 종류를 다시 읽었다.
		/// 캐시가 없으면(읽는 중일 수 있다) 진행 중인 조회 결과가 이 목록보다 옛것일 수 있으므로 버리게 한다.
		/// </summary>
		public static void Update(SqlManager manager, TreeNodeType type, IReadOnlyList<string> names)
		{
			var key = GetKey(manager);
			if (objectNameCache.TryGetValue(key, out var entry) && entry.Generation == generations.GetValueOrDefault(key))
			{
				if (objectNameCache.TryUpdate(key, (entry.Generation, entry.Names.With(type, names)), entry))
				{
					return;
				}
			}

			Invalidate(key);
		}

		public static void Invalidate(SqlManager manager)
		{
			Invalidate(GetKey(manager));
		}

		public static void Invalidate(string connectionId, string database)
		{
			Invalidate(GetKey(connectionId, database));
		}

		private static void Invalidate(string key)
		{
			generations.AddOrUpdate(key, 1, static (_, generation) => generation + 1);
			objectNameCache.TryRemove(key, out _);
		}

		/// <summary>
		/// 연결 하나에 딸린 캐시를 모두 버린다(연결 삭제/수정 시).
		/// </summary>
		public static void InvalidateConnection(string connectionId)
		{
			var prefix = $"{connectionId}/";
			foreach (var key in AllKeys().Where(x => x.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
			{
				Invalidate(key);
			}
		}

		public static void InvalidateAll()
		{
			foreach (var key in AllKeys())
			{
				Invalidate(key);
			}
		}

		/// <summary>
		/// 캐시에 있거나 한 번이라도 읽기 시작한(읽는 중일 수 있는) 키.
		/// </summary>
		private static List<string> AllKeys() => objectNameCache.Keys.Concat(loadLocks.Keys).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

		private static string GetKey(SqlManager manager) => GetKey(manager.Id, manager.CurrentDatabase);

		private static string GetKey(string connectionId, string database) => $"{connectionId}/{database}";
	}
}
