using SqlServerWorkspace.Data;
using SqlServerWorkspace.DataModels;
using SqlServerWorkspace.Enums;

using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;

namespace SqlServerWorkspace
{
	/// <summary>
	/// 트리 노드를 만들고, 펼칠 때 서버에서 자식을 읽어 채운다.
	/// 조회는 백그라운드에서 하고 노드 갱신은 호출한 스레드(UI)로 돌아와서 한다.
	/// 예전에는 모든 조회가 UI 스레드에서 동기로 돌아, 느린 서버나 접속 실패 시 창 전체가 멈췄다.
	/// </summary>
	public static class TreeViewManager
	{
		/// <summary>
		/// 진행 중인 로딩. 같은 노드를 연달아 펼치거나 새로고침해도 조회가 한 번만 나가게 한다.
		/// </summary>
		private static readonly ConditionalWeakTable<TreeNode, Task<bool>> loadingTasks = new();

		#region Node Factory
		public static TreeNode CreateServerNode(SqlManager connection)
		{
			var serverNode = new TreeNode(connection.DisplayName, TreeNodeType.ServerNode, TreePath.Root(connection.Id), ResourceManager.ServerIcon, ResourceManager.ServerIconColor);

			// 설정에 DB를 적어 두었으면 서버에 묻지 않고 그 DB들만 보여준다.
			var databases = connection.GetConfiguredDatabases();
			if (databases.Count > 0)
			{
				serverNode.Children = new ObservableCollection<TreeNode>(databases.Select(x => CreateDatabaseNode(connection.Id, x)));
				serverNode.IsLoaded = true;
				serverNode.IsExpanded = true;
			}

			return serverNode;
		}

		/// <summary>
		/// DB 노드는 조회 없이 Table/View/Function/Procedure 타이틀을 바로 갖는다.
		/// 예전에는 DB를 클릭해야 타이틀이 생겨서 펼침 화살표도 보이지 않았다.
		/// </summary>
		public static TreeNode CreateDatabaseNode(string connectionId, string database)
		{
			var databaseNode = new TreeNode(database, TreeNodeType.DatabaseNode, TreePath.ForDatabase(connectionId, database), ResourceManager.DatabaseIcon, ResourceManager.DatabaseIconColor);
			databaseNode.Children = CreateTitleNodes(databaseNode.Path);
			databaseNode.IsLoaded = true;
			return databaseNode;
		}

		public static ObservableCollection<TreeNode> CreateTitleNodes(string databasePath)
		{
			return
			[
				new TreeNode(TreePath.TableTitle, TreeNodeType.TableTitleNode, TreePath.Combine(databasePath, TreePath.TableTitle), ResourceManager.TableIcon, ResourceManager.TableIconColor),
				new TreeNode(TreePath.ViewTitle, TreeNodeType.ViewTitleNode, TreePath.Combine(databasePath, TreePath.ViewTitle), ResourceManager.ViewIcon, ResourceManager.ViewIconColor),
				new TreeNode(TreePath.FunctionTitle, TreeNodeType.FunctionTitleNode, TreePath.Combine(databasePath, TreePath.FunctionTitle), ResourceManager.FunctionIcon, ResourceManager.FunctionIconColor),
				new TreeNode(TreePath.ProcedureTitle, TreeNodeType.ProcedureTitleNode, TreePath.Combine(databasePath, TreePath.ProcedureTitle), ResourceManager.ProcedureIcon, ResourceManager.ProcedureIconColor),
			];
		}

		public static TreeNode CreateObjectNode(string parentPath, string name, TreeNodeType type)
		{
			var (icon, color) = GetIcon(type);
			return new TreeNode(name, type, TreePath.Combine(parentPath, name), icon, color);
		}

		public static (string Icon, string Color) GetIcon(TreeNodeType type) => type switch
		{
			TreeNodeType.ServerNode => (ResourceManager.ServerIcon, ResourceManager.ServerIconColor),
			TreeNodeType.DatabaseNode => (ResourceManager.DatabaseIcon, ResourceManager.DatabaseIconColor),
			TreeNodeType.TableNode or TreeNodeType.TableTitleNode => (ResourceManager.TableIcon, ResourceManager.TableIconColor),
			TreeNodeType.ViewNode or TreeNodeType.ViewTitleNode => (ResourceManager.ViewIcon, ResourceManager.ViewIconColor),
			TreeNodeType.FunctionNode or TreeNodeType.FunctionTitleNode => (ResourceManager.FunctionIcon, ResourceManager.FunctionIconColor),
			TreeNodeType.ProcedureNode or TreeNodeType.ProcedureTitleNode => (ResourceManager.ProcedureIcon, ResourceManager.ProcedureIconColor),
			_ => (string.Empty, string.Empty)
		};

		/// <summary>
		/// 객체 종류의 타이틀 이름(경로 구간). 예) ProcedureNode → "Procedure"
		/// </summary>
		public static string GetTitle(TreeNodeType type) => type switch
		{
			TreeNodeType.TableNode or TreeNodeType.TableTitleNode => TreePath.TableTitle,
			TreeNodeType.ViewNode or TreeNodeType.ViewTitleNode => TreePath.ViewTitle,
			TreeNodeType.FunctionNode or TreeNodeType.FunctionTitleNode => TreePath.FunctionTitle,
			TreeNodeType.ProcedureNode or TreeNodeType.ProcedureTitleNode => TreePath.ProcedureTitle,
			_ => string.Empty
		};

		public static TreeNodeType GetChildType(TreeNodeType titleType) => titleType switch
		{
			TreeNodeType.TableTitleNode => TreeNodeType.TableNode,
			TreeNodeType.ViewTitleNode => TreeNodeType.ViewNode,
			TreeNodeType.FunctionTitleNode => TreeNodeType.FunctionNode,
			TreeNodeType.ProcedureTitleNode => TreeNodeType.ProcedureNode,
			_ => TreeNodeType.None
		};

		/// <summary>
		/// 객체가 원래 속한 타이틀 노드(예: {id}/{db}/Procedure). 프로시저 아래의 참조 노드도 원래 목록을 찾는다.
		/// </summary>
		public static TreeNode? FindTitleNode(string connectionId, string database, TreeNodeType objectType)
		{
			var title = GetTitle(objectType);
			return title.Length == 0 ? null : ResourceManager.FindNode(TreePath.ForTitle(connectionId, database, title));
		}

		/// <summary>
		/// 객체 노드의 원래 위치 경로. 참조 노드든 목록 노드든 같은 개체면 같은 값이다.
		/// </summary>
		public static string GetCanonicalPath(TreeNode node)
		{
			return TreePath.ForObject(node.ConnectionId, node.GetDatabaseName(), GetTitle(node.Type), node.Name);
		}
		#endregion

		#region Loading
		/// <summary>
		/// DB 노드의 타이틀을 다시 만든다(펼쳐 둔 목록은 접힌다). 그 DB의 객체 이름 캐시도 버린다.
		/// </summary>
		public static void MakeDatabaseTree(TreeNode databaseNode)
		{
			databaseNode.Children = CreateTitleNodes(databaseNode.Path);
			databaseNode.IsLoaded = true;
			databaseNode.IsExpanded = true;
			Cache.Invalidate(databaseNode.ConnectionId, databaseNode.GetDatabaseName());
		}

		/// <summary>
		/// 노드의 자식을 서버에서 읽어 채운다. 이미 읽는 중이면 그 작업을 같이 기다린다.
		/// 다시 읽을 때는 이름이 같은 기존 노드를 그대로 두어 펼침/선택/참조 상태가 유지된다.
		/// </summary>
		/// <returns>성공 여부</returns>
		public static Task<bool> LoadChildrenAsync(TreeNode node)
		{
			if (loadingTasks.TryGetValue(node, out var running))
			{
				return running;
			}

			var task = LoadChildrenCoreAsync(node);
			if (!task.IsCompleted)
			{
				loadingTasks.AddOrUpdate(node, task);
			}

			return task;
		}

		private static async Task<bool> LoadChildrenCoreAsync(TreeNode node)
		{
			var connection = ResourceManager.GetSqlManager(node);
			if (connection == null)
			{
				return false;
			}

			node.IsLoading = true;
			using var activity = Common.BeginActivity(node.Type == TreeNodeType.ProcedureNode ? $"{node.Name} 참조 분석" : $"{node.Name} 목록 읽기");
			try
			{
				switch (node.Type)
				{
					case TreeNodeType.ServerNode:
						{
							// 설정에 DB를 적어 두었으면 새로고침해도 그 DB들만 보여준다(CreateServerNode와 같은 규칙).
							// 예전에는 서버 노드에서 F5를 누르면 설정을 무시하고 서버의 DB를 모두 보여줬다.
							var configured = connection.GetConfiguredDatabases();
							List<string> names;
							if (configured.Count > 0)
							{
								names = configured.ToList();
							}
							else
							{
								var server = connection.ForDatabase(string.Empty);
								names = await Task.Run(() => server.SelectDatabaseNames().ToList());
							}
							MergeChildren(node, names.Select(x => CreateDatabaseNode(connection.Id, x)));
						}
						break;

					case TreeNodeType.DatabaseNode:
						node.Children = CreateTitleNodes(node.Path);
						Cache.Invalidate(connection.Id, node.GetDatabaseName());
						break;

					case TreeNodeType.TableTitleNode:
					case TreeNodeType.ViewTitleNode:
					case TreeNodeType.FunctionTitleNode:
					case TreeNodeType.ProcedureTitleNode:
						{
							var database = connection.ForDatabase(node.GetDatabaseName());
							var childType = GetChildType(node.Type);

							var names = await Task.Run(() => (node.Type switch
							{
								TreeNodeType.TableTitleNode => database.SelectTableNames(),
								TreeNodeType.ViewTitleNode => database.SelectViewNames(),
								TreeNodeType.FunctionTitleNode => database.SelectFunctionNames(),
								_ => database.SelectProcedureNames()
							}).ToList());

							// 방금 읽은 목록으로 캐시의 그 종류만 바꾼다. 예전에는 캐시 전체를 버려,
							// 바로 다음에 프로시저를 펼치거나(참조 분석) 탭을 열면 네 종류를 모두 다시 읽었다.
							Cache.Update(database, childType, names);
							// 다음에 프로시저를 펼치거나 탭을 열 때 기다리지 않게 나머지 이름도 백그라운드로 읽어 둔다.
							_ = Cache.Prefetch(database);

							MergeChildren(node, names.Select(x => CreateObjectNode(node.Path, x, childType)));
							node.Badge = names.Count.ToString("N0");
						}
						break;

					case TreeNodeType.ProcedureNode:
						{
							var database = connection.ForDatabase(node.GetDatabaseName());
							var name = node.Name;
							var references = await Task.Run(() => SPReferenceAnalyzer.Analyze(database.GetObject(name), Cache.GetObjectNames(database), name));
							ApplyReferences(node, references);
						}
						break;

					default:
						return false;
				}

				node.IsLoaded = true;
				return true;
			}
			catch (Exception ex)
			{
				Common.Log($"[{node.Name}] 목록을 읽지 못했습니다: {ex.Message}", LogType.Error);
				return false;
			}
			finally
			{
				node.IsLoading = false;
				loadingTasks.Remove(node);

				// 필터가 켜져 있으면 새로 붙은 노드에도 적용한다.
				Common.RefreshMainWindow();
			}
		}

		/// <summary>
		/// 프로시저 노드에 참조 노드를 붙인다(트리에서 펼칠 때, 편집기에서 F6을 누를 때 공용).
		/// </summary>
		public static void ApplyReferences(TreeNode procedureNode, SPReferences references)
		{
			MergeChildren(procedureNode, SPReferenceAnalyzer.BuildReferenceNodes(procedureNode, references));
			procedureNode.IsLoaded = true;
		}

		/// <summary>
		/// 새 목록으로 자식을 바꾸되, 종류와 이름이 같은 기존 노드는 그대로 둔다.
		/// 컬렉션을 통째로 바꾸므로 트리뷰 갱신도 한 번만 일어난다.
		/// </summary>
		private static void MergeChildren(TreeNode parent, IEnumerable<TreeNode> freshNodes)
		{
			var existing = new Dictionary<(TreeNodeType, string), TreeNode>();
			foreach (var child in parent.Children)
			{
				existing.TryAdd((child.Type, child.Name), child);
			}

			var merged = freshNodes.Select(x => existing.TryGetValue((x.Type, x.Name), out var old) ? old : x).ToList();
			parent.Children = new ObservableCollection<TreeNode>(merged);
		}

		/// <summary>
		/// 아직 읽지 않았으면 읽은 뒤 펼친다.
		/// </summary>
		public static async Task ExpandAsync(TreeNode node)
		{
			if (node.IsLazy && !node.IsLoaded)
			{
				var isLoaded = await LoadChildrenAsync(node);
				if (!isLoaded)
				{
					// 실패했으면 접어 둬야 다시 눌러 재시도할 수 있다.
					node.IsExpanded = false;
					return;
				}
			}

			node.IsExpanded = true;
		}

		public static async Task ToggleAsync(TreeNode node)
		{
			if (node.IsExpanded)
			{
				node.IsExpanded = false;
				return;
			}

			await ExpandAsync(node);
		}

		/// <summary>
		/// F5/Refresh. DB 노드는 타이틀을 새로 만들고, 목록 노드는 다시 읽는다.
		/// 테이블 같은 개체 노드에서 누르면 그 개체가 들어 있는 목록을 다시 읽는다.
		/// </summary>
		public static async Task RefreshAsync(TreeNode node)
		{
			switch (node.Type)
			{
				case TreeNodeType.DatabaseNode:
					MakeDatabaseTree(node);
					Common.RefreshMainWindow();
					break;

				case TreeNodeType.ServerNode:
				case TreeNodeType.TableTitleNode:
				case TreeNodeType.ViewTitleNode:
				case TreeNodeType.FunctionTitleNode:
				case TreeNodeType.ProcedureTitleNode:
				case TreeNodeType.ProcedureNode:
					if (await LoadChildrenAsync(node))
					{
						node.IsExpanded = true;
					}
					break;

				case TreeNodeType.TableNode:
				case TreeNodeType.ViewNode:
				case TreeNodeType.FunctionNode:
					{
						var parent = ResourceManager.FindNode(node.ParentPath);
						if (parent != null)
						{
							await RefreshAsync(parent);
						}
					}
					break;

				default:
					break;
			}
		}
		#endregion
	}
}
