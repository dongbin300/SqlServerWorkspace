using SqlServerWorkspace.Data;
using SqlServerWorkspace.Enums;

using System.Windows;
using System.Windows.Controls;

namespace SqlServerWorkspace.Views
{
	/// <summary>
	/// ConnectionView.xaml에 대한 상호 작용 논리
	/// 새 연결 추가와 기존 연결 수정(트리의 서버 노드 → Edit Connection)을 같이 처리한다.
	/// </summary>
	public partial class ConnectionView : Window
	{
		private readonly SqlManager? editingConnection;

		public ConnectionView()
		{
			InitializeComponent();

			AuthenticationComboBox.SelectedIndex = 0;
		}

		public ConnectionView(SqlManager connection) : this()
		{
			editingConnection = connection;

			Title = "Edit Connection";
			ServerTextBox.Text = connection.Server;
			AuthenticationComboBox.SelectedIndex = connection.AuthenticationType == AuthenticationType.WindowsAuthentication ? 1 : 0;
			DatabaseTextBox.Text = connection.Database;
			UserTextBox.Text = connection.User;
			PasswordTextBox.Password = connection.Password;
		}

		private void OkButton_Click(object sender, RoutedEventArgs e)
		{
			// 항목 순서: 0 = SQL Server Authentication, 1 = Windows Authentication
			var authenticationType = AuthenticationComboBox.SelectedIndex == 1 ? AuthenticationType.WindowsAuthentication : AuthenticationType.SqlServerAuthentication;
			var server = ServerTextBox.Text.Trim();
			var database = DatabaseTextBox.Text.Trim();
			var user = UserTextBox.Text.Trim();
			var password = PasswordTextBox.Password;

			// 예전에는 빈 서버 이름도 그대로 저장되어, 지울 방법도 없는 연결이 트리에 남았다.
			if (string.IsNullOrEmpty(server))
			{
				MessageBox.Show(this, "서버를 입력하세요.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
				ServerTextBox.Focus();
				return;
			}

			if (authenticationType == AuthenticationType.SqlServerAuthentication && string.IsNullOrEmpty(user))
			{
				MessageBox.Show(this, "SQL Server 인증은 사용자를 입력해야 합니다.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
				UserTextBox.Focus();
				return;
			}

			if (authenticationType == AuthenticationType.WindowsAuthentication)
			{
				user = string.Empty;
				password = string.Empty;
			}

			if (editingConnection != null)
			{
				var documentPane = (Common.MainWindow as MainWindow)?.DocumentPane;
				var isSameTarget = ResourceManager.IsSameConnectionTarget(editingConnection, authenticationType, server, user);

				// 서버/인증/계정이 바뀌면 이 연결로 열어 둔 탭은 예전 서버를 계속 가리킨다. 닫고 새 연결로 연다.
				if (!isSameTarget && documentPane != null)
				{
					var tabs = documentPane.GetConnectionTabs(editingConnection.Id);
					if (tabs.Count > 0 && !UserPrompt.Confirm($"서버나 인증 정보가 바뀌어 이 연결로 열어 둔 탭 {tabs.Count}개를 닫습니다. 저장하지 않은 내용은 사라집니다.{Environment.NewLine}계속할까요?", Title))
					{
						return;
					}

					foreach (var tab in tabs)
					{
						tab.Close();
					}
				}

				var isPasswordChanged = !string.Equals(editingConnection.Password, password, StringComparison.Ordinal);
				ResourceManager.UpdateConnection(editingConnection, authenticationType, server, database, user, password);

				// 같은 서버/계정이면 탭은 그대로 두고 바뀐 비밀번호만 반영한다. 예전에는 비밀번호를 고쳐도 열린 탭은 계속 로그인에 실패했다.
				if (isSameTarget && isPasswordChanged && documentPane != null)
				{
					foreach (var manager in documentPane.GetConnectionTabManagers(editingConnection.Id))
					{
						manager.Password = password;
					}
				}
			}
			else
			{
				ResourceManager.AddConnection(new SqlManager(authenticationType, server)
				{
					Database = database,
					User = user,
					Password = password
				});
			}

			DialogResult = true;
			Close();
		}

		private void CancelButton_Click(object sender, RoutedEventArgs e)
		{
			DialogResult = false;
			Close();
		}

		private void AuthenticationComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
		{
			UserTextBox.IsEnabled = AuthenticationComboBox.SelectedIndex == 0;
			PasswordTextBox.IsEnabled = AuthenticationComboBox.SelectedIndex == 0;
		}
	}
}
