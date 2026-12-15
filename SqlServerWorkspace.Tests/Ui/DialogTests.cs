using AvalonDock.Layout;

using SqlServerWorkspace.Data;
using SqlServerWorkspace.DataModels;
using SqlServerWorkspace.Enums;
using SqlServerWorkspace.Tests.Infrastructure;
using SqlServerWorkspace.Views;

using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Threading;

namespace SqlServerWorkspace.Tests.Ui
{
	/// <summary>
	/// 모달 대화상자를 실제로 띄우고, 메시지 루프 안에서 버튼을 눌러 닫는다.
	/// </summary>
	public class DialogTests
	{
		private static void Press(Button button)
		{
			// 자동화 피어로 누르면 실제 클릭과 같은 경로(IsCancel/IsDefault 처리 포함)를 탄다.
			((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();
		}

		private static void Later(Action action)
		{
			Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, action);
		}

		[Fact]
		public void NameView_CancelClosesWithFalse_OkReturnsTrimmedName()
		{
			WpfApp.Run(() =>
			{
				var cancelView = new NameView { NameText = "x", Left = -20000, Top = -20000, ShowInTaskbar = false };
				Later(() => Press(cancelView.CancelButton));
				Assert.False(cancelView.ShowDialog());

				var okView = new NameView { NameText = "x", Left = -20000, Top = -20000, ShowInTaskbar = false };
				Later(() =>
				{
					okView.NameTextBox.Text = "  new_name  ";
					Press(okView.OkButton);
				});
				Assert.True(okView.ShowDialog());
				Assert.Equal("new_name", okView.NameText);
			});
		}

		[Fact]
		public void ConnectionView_EditModePrefillsAndUpdates()
		{
			WpfApp.Run(() =>
			{
				try
				{
					var connection = new SqlManager(AuthenticationType.SqlServerAuthentication, "srv") { User = "sa", Password = "pw", Database = "db1" };
					ResourceManager.AddConnection(connection);

					var view = new ConnectionView(connection) { Left = -20000, Top = -20000, ShowInTaskbar = false };
					Assert.Equal("srv", view.ServerTextBox.Text);
					Assert.Equal("db1", view.DatabaseTextBox.Text);
					Assert.Equal("pw", view.PasswordTextBox.Password);

					Later(() =>
					{
						view.DatabaseTextBox.Text = "db1, db2";
						Press(view.OkButton);
					});
					Assert.True(view.ShowDialog());

					Assert.Equal("db1, db2", connection.Database);
					Assert.Equal(["db1", "db2"], connection.Nodes.Single().Children.Select(x => x.Name));

					var cancelView = new ConnectionView(connection) { Left = -20000, Top = -20000, ShowInTaskbar = false };
					Later(() => Press(cancelView.CancelButton));
					Assert.False(cancelView.ShowDialog());
				}
				finally
				{
					ResourceManager.RootNodes.Clear();
					ResourceManager.Connections.Clear();
					File.Delete(AppPaths.ConnectionFile);
				}
			});
		}

		/// <summary>
		/// 이 연결로 연 탭 자리(편집기 없이 탭 키와 연결 사본만 갖는다).
		/// </summary>
		private static (LayoutDocument Document, EditorTabContext Context) AddFakeTab(MainWindow window, SqlManager connection, string name)
		{
			var key = TabManager.GetTabKey(connection.Id, "db1", TreeNodeType.ProcedureNode, name);
			var context = new EditorTabContext { Key = key, Manager = connection.ForDatabase("db1"), Type = TreeNodeType.ProcedureNode, ObjectName = name, Title = name };
			var document = new LayoutDocument { Title = name, ContentId = key, Content = new Microsoft.Web.WebView2.Wpf.WebView2 { Tag = context } };
			window.EntryDocumentPane.Children.Add(document);
			return (document, context);
		}

		[Fact]
		public void EditConnection_ServerChange_ClosesItsTabsAndUsesNewId()
		{
			WpfApp.Run(() =>
			{
				var window = TestWindows.CreateMainWindow();
				try
				{
					var connection = new SqlManager(AuthenticationType.SqlServerAuthentication, "prod01") { User = "sa", Password = "pw", Database = "db1" };
					ResourceManager.AddConnection(connection);
					var oldId = connection.Id;
					var (document, _) = AddFakeTab(window, connection, "usp_x");

					// 닫기를 거절하면 아무것도 바뀌지 않고 창도 그대로다.
					var confirms = 0;
					UserPrompt.Confirm = (_, _) => { confirms++; return false; };
					var declined = new ConnectionView(connection) { Left = -20000, Top = -20000, ShowInTaskbar = false };
					var stayedOpen = false;
					Later(() =>
					{
						declined.ServerTextBox.Text = "dev01";
						Press(declined.OkButton);
						stayedOpen = declined.IsVisible;
						Press(declined.CancelButton);
					});
					Assert.False(declined.ShowDialog());
					Assert.True(stayedOpen);
					Assert.Equal(1, confirms);
					Assert.Equal("prod01", connection.Server);
					Assert.Contains(document, window.EntryDocumentPane.Children);

					// 예전에는 Id를 유지해서, 서버를 바꾼 뒤 트리에서 같은 개체를 열면 prod01에 연결된 예전 탭이 열렸다.
					UserPrompt.Confirm = (_, _) => true;
					var view = new ConnectionView(connection) { Left = -20000, Top = -20000, ShowInTaskbar = false };
					Later(() =>
					{
						view.ServerTextBox.Text = "dev01";
						Press(view.OkButton);
					});
					Assert.True(view.ShowDialog());

					Assert.Equal("dev01", connection.Server);
					Assert.NotEqual(oldId, connection.Id);
					Assert.DoesNotContain(document, window.EntryDocumentPane.Children);
					Assert.Equal(TreePath.Root(connection.Id), connection.Nodes.Single().Path);
				}
				finally
				{
					TestWindows.Close(window);
					File.Delete(AppPaths.ConnectionFile);
				}
			});
		}

		[Fact]
		public void EditConnection_PasswordOnly_KeepsTabsAndUpdatesThem()
		{
			WpfApp.Run(() =>
			{
				var window = TestWindows.CreateMainWindow();
				try
				{
					var connection = new SqlManager(AuthenticationType.SqlServerAuthentication, "srv") { User = "sa", Password = "wrong", Database = "db1" };
					ResourceManager.AddConnection(connection);
					var id = connection.Id;
					var (document, context) = AddFakeTab(window, connection, "usp_x");

					var confirms = 0;
					UserPrompt.Confirm = (_, _) => { confirms++; return true; };
					var view = new ConnectionView(connection) { Left = -20000, Top = -20000, ShowInTaskbar = false };
					Later(() =>
					{
						view.PasswordTextBox.Password = "right";
						Press(view.OkButton);
					});
					Assert.True(view.ShowDialog());

					// 같은 서버/계정이면 탭은 그대로 두고 비밀번호만 반영한다. 예전에는 열린 탭이 계속 로그인에 실패했다.
					Assert.Equal(0, confirms);
					Assert.Equal(id, connection.Id);
					Assert.Contains(document, window.EntryDocumentPane.Children);
					Assert.Equal("right", context.Manager.Password);
				}
				finally
				{
					TestWindows.Close(window);
					File.Delete(AppPaths.ConnectionFile);
				}
			});
		}
	}
}
