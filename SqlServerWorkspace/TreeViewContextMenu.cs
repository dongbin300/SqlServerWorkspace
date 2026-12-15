using AvalonDock.Layout;

using SqlServerWorkspace.Data;
using SqlServerWorkspace.DataModels;
using SqlServerWorkspace.Enums;
using SqlServerWorkspace.Views;

using System.Windows.Controls;
using System.Windows.Input;

namespace SqlServerWorkspace
{
	public class TreeViewContextMenu
	{
		/// <summary>
		/// 노드 종류별 메뉴 구성. (표시 문자열, 기능) 목록이라 화면 없이도 검증할 수 있다.
		/// </summary>
		public static List<(string Header, ContextMenuFunction Function)> GetMenuItems(TreeNode node)
		{
			return node.Type switch
			{
				TreeNodeType.ServerNode =>
				[
					("Refresh (F5)", ContextMenuFunction.Refresh),
					("Edit Connection", ContextMenuFunction.EditConnection),
					("Remove Connection", ContextMenuFunction.RemoveConnection),
				],

				TreeNodeType.DatabaseNode =>
				[
					("New Query (Ctrl+N)", ContextMenuFunction.NewQuery),
					("Refresh (F5)", ContextMenuFunction.Refresh),
				],

				TreeNodeType.TableTitleNode =>
				[
					("New Table (Ctrl+N)", ContextMenuFunction.NewTable),
					("Refresh (F5)", ContextMenuFunction.Refresh),
				],

				TreeNodeType.ViewTitleNode =>
				[
					("New View (Ctrl+N)", ContextMenuFunction.New),
					("Refresh (F5)", ContextMenuFunction.Refresh),
				],

				TreeNodeType.FunctionTitleNode =>
				[
					("New Function (Ctrl+N)", ContextMenuFunction.New),
					("Refresh (F5)", ContextMenuFunction.Refresh),
				],

				TreeNodeType.ProcedureTitleNode =>
				[
					("New Procedure (Ctrl+N)", ContextMenuFunction.New),
					("Refresh (F5)", ContextMenuFunction.Refresh),
				],

				TreeNodeType.TableNode =>
				[
					("Open (Enter)", ContextMenuFunction.Open),
					("Edit", ContextMenuFunction.Edit),
					("Rename (F2)", ContextMenuFunction.Rename),
				],

				TreeNodeType.ProcedureNode =>
				[
					("Open (Enter)", ContextMenuFunction.Open),
					("Refresh References (F5)", ContextMenuFunction.Refresh),
					("Duplicate (Ctrl+D)", ContextMenuFunction.Copy),
					("Rename (F2)", ContextMenuFunction.Rename),
					("Remove (Del)", ContextMenuFunction.Remove),
				],

				TreeNodeType.ViewNode or TreeNodeType.FunctionNode =>
				[
					("Open (Enter)", ContextMenuFunction.Open),
					("Duplicate (Ctrl+D)", ContextMenuFunction.Copy),
					("Rename (F2)", ContextMenuFunction.Rename),
					("Remove (Del)", ContextMenuFunction.Remove),
				],

				_ => []
			};
		}

		/// <summary>
		/// 트리 단축키 → 기능. 해당 노드에서 의미 없는 키는 None.
		/// </summary>
		public static ContextMenuFunction GetShortcutFunction(Key key, ModifierKeys modifiers, TreeNode node)
		{
			var isControlDown = (modifiers & ModifierKeys.Control) == ModifierKeys.Control;
			var isOtherModifierDown = (modifiers & (ModifierKeys.Alt | ModifierKeys.Shift | ModifierKeys.Windows)) != 0;

			if (isOtherModifierDown)
			{
				return ContextMenuFunction.None;
			}

			if (isControlDown)
			{
				return key switch
				{
					Key.D when node.Type is TreeNodeType.ViewNode or TreeNodeType.FunctionNode or TreeNodeType.ProcedureNode => ContextMenuFunction.Copy,
					Key.N when node.Type == TreeNodeType.DatabaseNode => ContextMenuFunction.NewQuery,
					Key.N when node.Type is TreeNodeType.TableTitleNode or TreeNodeType.TableNode => ContextMenuFunction.NewTable,
					Key.N when node.Type is TreeNodeType.ViewTitleNode or TreeNodeType.FunctionTitleNode or TreeNodeType.ProcedureTitleNode
						or TreeNodeType.ViewNode or TreeNodeType.FunctionNode or TreeNodeType.ProcedureNode => ContextMenuFunction.New,
					_ => ContextMenuFunction.None
				};
			}

			return key switch
			{
				Key.F2 when node.IsObjectNode => ContextMenuFunction.Rename,
				Key.Delete when node.IsObjectNode => ContextMenuFunction.Remove,
				Key.F5 => ContextMenuFunction.Refresh,
				Key.Enter => ContextMenuFunction.Open,
				_ => ContextMenuFunction.None
			};
		}

		public static ContextMenu? BuildContextMenu(TreeNode node, System.Windows.RoutedEventHandler onClick)
		{
			var items = GetMenuItems(node);
			if (items.Count == 0)
			{
				return null;
			}

			// 컨테이너(TreeViewItem)가 아니라 노드를 들고 있는다. 가상화 Recycling 모드에서는
			// 메뉴가 떠 있는 사이 컨테이너가 다른 노드에 재사용될 수 있다.
			var contextMenu = new ContextMenu { Tag = node };
			foreach (var (header, function) in items)
			{
				var menu = new MenuItem { Header = header, Tag = function };
				menu.Click += onClick;
				contextMenu.Items.Add(menu);
			}

			return contextMenu;
		}

		/// <summary>
		/// 컨텍스트 메뉴와 단축키가 함께 쓰는 실행 경로. connection은 DB가 정해지지 않은 원본 연결이다.
		/// </summary>
		public static async Task ProcessMenu(ContextMenuFunction function, TreeNode node, SqlManager connection, LayoutDocumentPane entryPane)
		{
			switch (node.Type)
			{
				case TreeNodeType.ServerNode:
					await ProcessServerNode(function, node, connection, entryPane);
					break;

				case TreeNodeType.DatabaseNode:
					await ProcessDatabaseNode(function, node, connection, entryPane);
					break;

				case TreeNodeType.TableTitleNode:
				case TreeNodeType.ViewTitleNode:
				case TreeNodeType.FunctionTitleNode:
				case TreeNodeType.ProcedureTitleNode:
					await ProcessTitleNode(function, node, connection, entryPane);
					break;

				case TreeNodeType.TableNode:
				case TreeNodeType.ViewNode:
				case TreeNodeType.FunctionNode:
				case TreeNodeType.ProcedureNode:
					await ProcessObjectNode(function, node, connection, entryPane);
					break;

				default:
					break;
			}
		}

		private static async Task ProcessServerNode(ContextMenuFunction function, TreeNode node, SqlManager connection, LayoutDocumentPane entryPane)
		{
			switch (function)
			{
				case ContextMenuFunction.Open:
					await TreeViewManager.ToggleAsync(node);
					break;

				case ContextMenuFunction.Refresh:
					await TreeViewManager.RefreshAsync(node);
					break;

				case ContextMenuFunction.EditConnection:
					{
						var view = new ConnectionView(connection) { Owner = Common.MainWindow };
						view.ShowDialog();
					}
					break;

				case ContextMenuFunction.RemoveConnection:
					if (!UserPrompt.Confirm($"'{connection.DisplayName}' 연결을 목록에서 지울까요?{Environment.NewLine}(서버의 데이터는 그대로입니다)", "Remove Connection"))
					{
						return;
					}

					entryPane.CloseConnectionTabs(connection.Id);
					ResourceManager.RemoveConnection(connection);
					Common.Log($"Remove Connection, {connection.DisplayName}", LogType.Success);
					break;

				default:
					break;
			}
		}

		private static async Task ProcessDatabaseNode(ContextMenuFunction function, TreeNode node, SqlManager connection, LayoutDocumentPane entryPane)
		{
			switch (function)
			{
				case ContextMenuFunction.NewQuery:
					await entryPane.OpenQueryTabAsync(connection, node.GetDatabaseName());
					break;

				case ContextMenuFunction.Open:
					await TreeViewManager.ToggleAsync(node);
					break;

				case ContextMenuFunction.Refresh:
					await TreeViewManager.RefreshAsync(node);
					break;

				default:
					break;
			}
		}

		private static async Task ProcessTitleNode(ContextMenuFunction function, TreeNode node, SqlManager connection, LayoutDocumentPane entryPane)
		{
			switch (function)
			{
				case ContextMenuFunction.NewTable:
					{
						var view = new TableEditView
						{
							Owner = Common.MainWindow,
							Manager = connection.ForDatabase(node.GetDatabaseName())
						};
						if (view.ShowDialog() ?? false)
						{
							await RefreshAndSelect(node, view.CreatedTableName);
						}
					}
					break;

				case ContextMenuFunction.New:
					await CreateNewObject(node, connection, entryPane);
					break;

				case ContextMenuFunction.Open:
					await TreeViewManager.ToggleAsync(node);
					break;

				case ContextMenuFunction.Refresh:
					await TreeViewManager.RefreshAsync(node);
					break;

				default:
					break;
			}
		}

		private static async Task ProcessObjectNode(ContextMenuFunction function, TreeNode node, SqlManager connection, LayoutDocumentPane entryPane)
		{
			var database = node.GetDatabaseName();

			switch (function)
			{
				case ContextMenuFunction.Open:
					await entryPane.OpenTabAsync(node);
					break;

				case ContextMenuFunction.Refresh:
					await TreeViewManager.RefreshAsync(node);
					break;

				case ContextMenuFunction.Edit:
					{
						if (node.Type != TreeNodeType.TableNode)
						{
							break;
						}

						var view = new TableEditView
						{
							Owner = Common.MainWindow,
							Manager = connection.ForDatabase(database),
							TableName = node.Name
						};
						if (view.ShowDialog() ?? false)
						{
							await RefreshTitleNode(node);
						}
					}
					break;

				case ContextMenuFunction.Rename:
					await Rename(node, connection, entryPane);
					break;

				case ContextMenuFunction.Copy:
					await Duplicate(node, connection, entryPane);
					break;

				case ContextMenuFunction.Remove:
					await Remove(node, connection, entryPane);
					break;

				case ContextMenuFunction.New:
				case ContextMenuFunction.NewTable:
					{
						// 개체 노드에서 Ctrl+N을 누르면 같은 종류로 새로 만든다.
						var titleNode = TreeViewManager.FindTitleNode(node.ConnectionId, database, node.Type);
						if (titleNode != null)
						{
							await ProcessTitleNode(function, titleNode, connection, entryPane);
						}
					}
					break;

				default:
					break;
			}
		}

		private static async Task Rename(TreeNode node, SqlManager connection, LayoutDocumentPane entryPane)
		{
			var database = node.GetDatabaseName();
			var originalName = node.Name;
			var newName = UserPrompt.AskName("Rename", originalName)?.Trim();
			if (string.IsNullOrWhiteSpace(newName) || newName.Equals(originalName, StringComparison.Ordinal))
			{
				return;
			}

			var manager = connection.ForDatabase(database);
			var result = await Task.Run(() => manager.RenameObject(node.Type, originalName, newName));
			if (!string.IsNullOrEmpty(result))
			{
				Common.Log(result, LogType.Error);
				return;
			}

			// 탭은 개체 이름으로 식별되므로, 열려 있던 탭은 닫아 이름 불일치를 막는다.
			entryPane.CloseObjectTab(connection.Id, database, node.Type, originalName);

			Common.Log($"Rename, {originalName} -> {newName}", LogType.Success);
			await RefreshAndSelect(node, DisplayNameOf(originalName, newName));
		}

		private static async Task Duplicate(TreeNode node, SqlManager connection, LayoutDocumentPane entryPane)
		{
			if (node.Type == TreeNodeType.TableNode)
			{
				Common.Log("테이블 복제는 지원하지 않습니다. 테이블 뷰의 Copy 버튼을 사용하세요.", LogType.Warning);
				return;
			}

			var database = node.GetDatabaseName();
			var originalName = node.Name;
			var newName = UserPrompt.AskName("Duplicate", $"{SqlObjectName.FromDisplayName(originalName).Name}_copy")?.Trim();
			if (string.IsNullOrWhiteSpace(newName) || newName.Equals(originalName, StringComparison.Ordinal))
			{
				return;
			}

			var manager = connection.ForDatabase(database);
			var result = await Task.Run(() => manager.CopyObject(node.Type, originalName, newName));

			if (!string.IsNullOrEmpty(result))
			{
				Common.Log(result, LogType.Error);
				return;
			}

			var displayName = DisplayNameOf(originalName, newName);
			Common.Log($"Duplicate, {originalName} -> {displayName}", LogType.Success);
			await RefreshAndSelect(node, displayName);

			// 복제한 객체를 바로 편집할 수 있게 열어 준다.
			await entryPane.OpenObjectTabAsync(connection, database, displayName, node.Type);
		}

		private static async Task Remove(TreeNode node, SqlManager connection, LayoutDocumentPane entryPane)
		{
			if (node.Type == TreeNodeType.TableNode)
			{
				// 테이블 삭제는 데이터까지 날아가므로 이 도구에서는 다루지 않는다.
				Common.Log("테이블 삭제는 지원하지 않습니다.", LogType.Warning);
				return;
			}

			var database = node.GetDatabaseName();
			var typeName = node.Type switch
			{
				TreeNodeType.ViewNode => "view",
				TreeNodeType.FunctionNode => "function",
				TreeNodeType.ProcedureNode => "procedure",
				_ => "object"
			};

			if (!UserPrompt.Confirm($"[{database}] '{node.Name}' {typeName}을(를) 삭제할까요?", "Remove"))
			{
				return;
			}

			var manager = connection.ForDatabase(database);
			var name = node.Name;
			var result = await Task.Run(() => manager.RemoveObject(node.Type, name));

			if (!string.IsNullOrEmpty(result))
			{
				Common.Log(result, LogType.Error);
				return;
			}

			entryPane.CloseObjectTab(connection.Id, database, node.Type, name);

			Common.Log($"Remove, {name}", LogType.Success);
			await RefreshTitleNode(node);
		}

		/// <summary>
		/// 빈 껍데기를 서버에 만든 뒤 편집기로 연다.
		/// 이렇게 해야 이후 열기/편집/저장 경로가 기존 객체와 완전히 같아진다.
		/// </summary>
		private static async Task CreateNewObject(TreeNode titleNode, SqlManager connection, LayoutDocumentPane entryPane)
		{
			var childType = TreeViewManager.GetChildType(titleNode.Type);
			var label = childType switch
			{
				TreeNodeType.ViewNode => "View",
				TreeNodeType.FunctionNode => "Function",
				TreeNodeType.ProcedureNode => "Procedure",
				_ => string.Empty
			};

			if (label.Length == 0)
			{
				return;
			}

			var input = UserPrompt.AskName($"New {label}", $"new_{label.ToLowerInvariant()}")?.Trim();
			if (string.IsNullOrWhiteSpace(input))
			{
				return;
			}

			var name = SqlObjectName.Parse(input).WithDefaultSchema();
			var query = GetNewObjectTemplate(childType, name);

			var database = titleNode.GetDatabaseName();
			var manager = connection.ForDatabase(database);
			var result = await Task.Run(() => manager.Execute(query));
			if (!string.IsNullOrEmpty(result))
			{
				Common.Log(result, LogType.Error);
				return;
			}

			Common.Log($"New {label}, {name.DisplayName}", LogType.Success);

			await RefreshAndSelect(titleNode, name.DisplayName);
			await entryPane.OpenObjectTabAsync(connection, database, name.DisplayName, childType);
		}

		public static string GetNewObjectTemplate(TreeNodeType type, SqlObjectName name)
		{
			var newLine = Environment.NewLine;
			return type switch
			{
				TreeNodeType.ViewNode => $"CREATE VIEW {name.Quoted}{newLine}AS{newLine}SELECT 1 AS dummy",
				TreeNodeType.FunctionNode => $"CREATE FUNCTION {name.Quoted} (){newLine}RETURNS INT{newLine}AS{newLine}BEGIN{newLine}\tRETURN 0{newLine}END",
				_ => $"CREATE PROCEDURE {name.Quoted}{newLine}AS{newLine}BEGIN{newLine}\tSET NOCOUNT ON;{newLine}END"
			};
		}

		/// <summary>
		/// 입력한 새 이름을 트리 표시 이름으로 바꾼다. 스키마를 생략하면 원본 스키마를 따른다.
		/// </summary>
		private static string DisplayNameOf(string originalDisplayName, string newName)
		{
			var original = SqlObjectName.FromDisplayName(originalDisplayName);
			var parsed = SqlObjectName.Parse(newName);
			return (string.IsNullOrEmpty(parsed.Schema) ? parsed with { Schema = original.Schema } : parsed).DisplayName;
		}

		/// <summary>
		/// 개체가 원래 들어 있는 목록(타이틀 노드)을 다시 읽는다.
		/// 프로시저 아래의 참조 노드에서 작업해도 원래 목록을 갱신한다(예전에는 부모가 프로시저라 아무 일도 안 했다).
		/// </summary>
		private static async Task<TreeNode?> RefreshTitleNode(TreeNode node)
		{
			var titleNode = node.IsTitleNode ? node : TreeViewManager.FindTitleNode(node.ConnectionId, node.GetDatabaseName(), node.Type);
			if (titleNode == null)
			{
				return null;
			}

			await TreeViewManager.RefreshAsync(titleNode);
			return titleNode;
		}

		private static async Task RefreshAndSelect(TreeNode node, string? displayName)
		{
			var titleNode = await RefreshTitleNode(node);
			if (titleNode == null || string.IsNullOrEmpty(displayName))
			{
				return;
			}

			var newNode = ResourceManager.FindNode(TreePath.Combine(titleNode.Path, displayName));
			if (newNode != null && Common.MainWindow is MainWindow mainWindow)
			{
				mainWindow.SelectNode(newNode);
			}
		}
	}
}
