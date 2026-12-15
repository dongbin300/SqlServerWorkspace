using Microsoft.Data.SqlClient;

using SqlServerWorkspace.DataModels;
using SqlServerWorkspace.Enums;
using SqlServerWorkspace.Extensions;

using System.Data;
using System.Text;
using System.Text.Json.Serialization;

namespace SqlServerWorkspace.Data
{
	public class SqlManager(AuthenticationType authenticationType, string server)
	{
		public const string ApplicationName = "SQL Server Workspace";

		public AuthenticationType AuthenticationType { get; set; } = authenticationType;

		/// <summary>
		/// 실행 중에만 쓰는 연결 식별자. 시작할 때마다 새로 만들므로 저장하지 않는다.
		/// </summary>
		[JsonIgnore]
		public string Id { get; set; } = string.Empty;

		public string Server { get; set; } = server;
		public string User { get; set; } = string.Empty;

		/// <summary>
		/// 실행 중에 쓰는 평문 비밀번호. 파일에는 StoredPassword(암호화)로만 남는다.
		/// 새로 넣으면 풀지 못했던 저장 값은 버린다.
		/// </summary>
		[JsonIgnore]
		public string Password
		{
			get => password;
			set
			{
				password = value ?? string.Empty;
				unreadableStoredPassword = null;
				IsPasswordUnreadable = false;
			}
		}
		private string password = string.Empty;

		/// <summary>
		/// 이 PC/계정에서 풀지 못한 저장 값. 비밀번호를 다시 넣기 전까지는 그대로 다시 저장한다.
		/// 예전에는 빈 문자열로 저장해, 다른 Windows 계정으로 한 번 실행하기만 해도 원래 계정의 비밀번호가 모두 지워졌다.
		/// </summary>
		private string? unreadableStoredPassword;

		/// <summary>
		/// connection.json의 "Password" 값. DPAPI로 암호화해 저장하고, 예전 파일의 평문 값도 읽는다.
		/// </summary>
		[JsonPropertyName("Password")]
		public string StoredPassword
		{
			get => unreadableStoredPassword ?? PasswordProtector.Protect(Password);
			set
			{
				Password = PasswordProtector.Unprotect(value, out var failed);
				if (failed)
				{
					unreadableStoredPassword = value;
					IsPasswordUnreadable = true;
				}
				HasLegacyPlainPassword = !string.IsNullOrEmpty(value) && !PasswordProtector.IsProtected(value);
			}
		}

		/// <summary>
		/// 저장된 비밀번호를 이 PC/Windows 계정에서 풀 수 없었는지(다른 PC에서 만든 파일 등).
		/// </summary>
		[JsonIgnore]
		public bool IsPasswordUnreadable { get; private set; }

		/// <summary>
		/// 예전 형식(평문)으로 저장된 비밀번호를 읽었는지. 읽은 뒤 암호화해 다시 저장한다.
		/// </summary>
		[JsonIgnore]
		public bool HasLegacyPlainPassword { get; private set; }

		/// <summary>
		/// 연결 설정에 저장된 데이터베이스 목록(쉼표 구분). 비어 있으면 서버의 데이터베이스를 모두 보여준다.
		/// 예전에는 트리를 탐색하며 이 값을 덮어써서, 연결을 하나 더 추가해 저장하는 순간
		/// 기존 연결의 설정이 마지막으로 클릭한 DB 하나로 바뀌어 버렸다.
		/// </summary>
		public string Database { get; set; } = string.Empty;

		/// <summary>
		/// 실제로 접속하는 데이터베이스. 설정(Database)과 분리했다.
		/// DB별 작업은 ForDatabase()로 만든 사본에서만 이 값을 쓴다.
		/// </summary>
		[JsonIgnore]
		public string CurrentDatabase { get; set; } = string.Empty;

		[JsonIgnore]
		public List<TreeNode> Nodes { get; set; } = [];

		/// <summary>
		/// 트리의 서버 노드에 보이는 이름. 예전에는 무작위 접미사가 붙은 Id(server_aB3x)가 그대로 보였다.
		/// </summary>
		[JsonIgnore]
		public string DisplayName => AuthenticationType == AuthenticationType.SqlServerAuthentication && !string.IsNullOrEmpty(User)
			? $"{Server} ({User})"
			: Server;

		public IReadOnlyList<string> GetConfiguredDatabases()
		{
			return Database
				.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
				.Distinct(StringComparer.OrdinalIgnoreCase)
				.ToList();
		}

		/// <summary>
		/// 같은 서버의 특정 DB로 접속하는 사본.
		/// 하나의 SqlManager를 트리 전체가 공유하며 Database를 바꿔 쓰던 방식은,
		/// 다른 DB를 클릭하는 순간 이미 열려 있던 탭의 저장/실행이 엉뚱한 DB로 나가는 문제가 있었다.
		/// </summary>
		public SqlManager ForDatabase(string database)
		{
			return new SqlManager(AuthenticationType, Server)
			{
				Id = Id,
				User = User,
				Password = Password,
				Database = Database,
				CurrentDatabase = database ?? string.Empty
			};
		}

		#region Base SQL Query
		/// <summary>
		/// 문자열을 이어 붙이면 비밀번호에 ';'나 '='가 있을 때 접속 문자열이 깨진다. 빌더로 만든다.
		/// Min Pool Size는 DB마다 유휴 연결을 계속 붙잡아 두므로 쓰지 않는다.
		/// </summary>
		public string GetConnectionString()
		{
			var builder = new SqlConnectionStringBuilder
			{
				DataSource = Server,
				ConnectTimeout = 10,
				Pooling = true,
				TrustServerCertificate = true,
				ApplicationName = ApplicationName
			};

			switch (AuthenticationType)
			{
				case AuthenticationType.WindowsAuthentication:
					builder.IntegratedSecurity = true;
					builder.Encrypt = SqlConnectionEncryptOption.Optional;
					break;

				case AuthenticationType.SqlServerAuthentication:
					builder.UserID = User;
					builder.Password = Password;
					break;

				default:
					return string.Empty;
			}

			if (!string.IsNullOrEmpty(CurrentDatabase))
			{
				builder.InitialCatalog = CurrentDatabase;
			}

			return builder.ConnectionString;
		}

		private SqlConnection OpenConnection()
		{
			var connection = new SqlConnection(GetConnectionString());
			try
			{
				connection.Open();
				return connection;
			}
			catch
			{
				connection.Dispose();
				throw;
			}
		}

		public string Execute(string query, params SqlParameter[] parameters)
		{
			try
			{
				using var connection = OpenConnection();
				using var command = new SqlCommand(query, connection);
				command.Parameters.AddRange(parameters);
				command.ExecuteNonQuery();

				return string.Empty;
			}
			catch (Exception ex)
			{
				return ex.Message;
			}
		}

		/// <summary>
		/// GO로 나뉜 스크립트를 한 연결에서 순서대로 실행한다. 실패하면 몇 번째 배치인지 붙여 돌려준다.
		/// 사용자가 쓴 SQL이므로 시간 제한 없이 실행하고, 취소 토큰으로 멈춘다.
		/// </summary>
		public string ExecuteScript(string script, CancellationToken cancellationToken = default)
		{
			return ExecuteBatches(SqlScript.SplitBatches(script), cancellationToken);
		}

		/// <summary>
		/// 배치들을 한 연결에서 순서대로 실행한다(편집기 저장은 저장할 배치만 골라 넘긴다).
		/// </summary>
		public string ExecuteBatches(IReadOnlyList<string> batches, CancellationToken cancellationToken = default)
		{
			if (batches.Count == 0)
			{
				return string.Empty;
			}

			var index = 0;
			SqlConnection? connection = null;
			try
			{
				connection = OpenConnection();
				for (; index < batches.Count; index++)
				{
					cancellationToken.ThrowIfCancellationRequested();

					using var command = CreateUserCommand(batches[index], connection);
					using var registration = cancellationToken.Register(static state => ((SqlCommand)state!).Cancel(), command);
					command.ExecuteNonQuery();
				}

				return GetTransactionWarning(RollbackOpenTransactions(connection));
			}
			catch (Exception ex)
			{
				var warning = GetTransactionWarning(RollbackOpenTransactions(connection));
				var message = cancellationToken.IsCancellationRequested ? CancelledMessage : ex.Message;
				if (batches.Count > 1 && index < batches.Count)
				{
					message = $"[배치 {index + 1}/{batches.Count}] {message}";
				}
				return warning.Length > 0 ? $"{message}{Environment.NewLine}{warning}" : message;
			}
			finally
			{
				connection?.Dispose();
			}
		}

		public const string CancelledMessage = "실행을 취소했습니다.";

		public const string OpenTransactionMessage = "실행이 끝났을 때 열려 있던 트랜잭션을 롤백했습니다. 이 도구는 실행할 때마다 연결을 새로 쓰므로 BEGIN TRAN을 쓰면 같은 실행 안에서 COMMIT까지 하세요.";

		public const string TransactionStateUnknownMessage = "실행이 끝났을 때 트랜잭션을 정리하지 못했습니다. 열린 트랜잭션이 있었다면 연결을 닫으면서 서버가 롤백합니다(COMMIT하지 않은 변경은 반영되지 않습니다).";

		/// <summary>
		/// RollbackOpenTransactions 결과에 맞는 안내. 알릴 것이 없으면 빈 문자열.
		/// </summary>
		public static string GetTransactionWarning(int rolledBackTransactionCount) => rolledBackTransactionCount switch
		{
			> 0 => OpenTransactionMessage,
			< 0 => TransactionStateUnknownMessage,
			_ => string.Empty
		};

		/// <summary>
		/// 사용자가 쓴 SQL을 실행하는 명령. 기본 30초 제한에 걸려 긴 스크립트가 중간에 끊기던 것을 없앴다(SSMS와 같다). 취소는 토큰으로 한다.
		/// </summary>
		internal static SqlCommand CreateUserCommand(string text, SqlConnection connection)
		{
			return new SqlCommand(text, connection) { CommandTimeout = 0 };
		}

		/// <summary>
		/// 사용자 SQL이 남긴 트랜잭션(BEGIN TRAN 후 COMMIT 없음, 오류로 중단 등)을 되돌린다.
		/// 그대로 연결을 닫으면 연결 풀에 트랜잭션이 열린 채 남아 잠금을 계속 잡고 있다가, 그 연결이 재사용될 때 조용히 롤백됐다
		/// (나중에 실행한 COMMIT은 "BEGIN TRANSACTION이 없다"며 실패해 변경이 사라진 것도 알 수 없었다).
		/// 큰 변경의 롤백은 오래 걸리므로 시간 제한을 두지 않는다.
		/// </summary>
		/// <returns>롤백하기 전의 트랜잭션 수준(@@TRANCOUNT). 없었거나 연결이 끊겼으면 0, 정리하지 못했으면 -1.</returns>
		private static int RollbackOpenTransactions(SqlConnection? connection)
		{
			if (connection == null || connection.State != ConnectionState.Open)
			{
				return 0;
			}

			try
			{
				using var command = new SqlCommand("DECLARE @count INT = @@TRANCOUNT; IF @count > 0 ROLLBACK; SELECT @count;", connection) { CommandTimeout = 0 };
				return Convert.ToInt32(command.ExecuteScalar());
			}
			catch
			{
				// 이 연결이 트랜잭션을 연 채 풀로 돌아가지 않게 풀을 비운다(물리 연결이 닫히면 서버가 롤백한다).
				SqlConnection.ClearPool(connection);
				return -1;
			}
		}

		public DataTable Select(string query, params SqlParameter[] parameters)
		{
			using var connection = OpenConnection();
			using var command = new SqlCommand(query, connection);
			command.Parameters.AddRange(parameters);
			using var reader = command.ExecuteReader();

			return ReadTable(reader);
		}

		public object? Scalar(string query, params SqlParameter[] parameters)
		{
			using var connection = OpenConnection();
			using var command = new SqlCommand(query, connection);
			command.Parameters.AddRange(parameters);

			var result = command.ExecuteScalar();
			return result == DBNull.Value ? null : result;
		}

		/// <summary>
		/// 결과 컬럼 이름을 앱이 지었다는 표시(DataColumn.ExtendedProperties의 키). 이름이 없거나 겹친 컬럼이다.
		/// 지은 이름(Column2, id_2)이 실제 컬럼 이름과 같을 수 있으므로 이런 컬럼은 테이블 컬럼으로 보지 않는다.
		/// </summary>
		public const string GeneratedColumnNameKey = "SqlServerWorkspace.GeneratedName";

		public static bool IsGeneratedColumnName(DataColumn column) => column.ExtendedProperties.ContainsKey(GeneratedColumnNameKey);

		/// <summary>
		/// 결과셋 하나를 DataTable로 읽는다. 행은 Unchanged 상태로 들어가므로 이후 편집 내용을 RowState로 구분할 수 있다.
		/// - 이름이 겹치는 컬럼(SELECT * 조인 등)은 접미사를 붙인다. 예전에는 DataTable이 예외를 던져 결과 전체가 실패했다.
		/// - geography/hierarchyid 같은 CLR 형식은 형식 어셈블리 없이 읽을 수 없어 바이트로 읽는다. 예전에는 테이블을 아예 열 수 없었다.
		/// </summary>
		internal static DataTable ReadTable(SqlDataReader reader)
		{
			var table = new DataTable();
			var isUserDefinedType = new bool[reader.FieldCount];
			var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

			for (int i = 0; i < reader.FieldCount; i++)
			{
				var fieldType = reader.GetFieldType(i);
				isUserDefinedType[i] = fieldType == null;

				var name = reader.GetName(i);
				var column = table.Columns.Add(MakeUniqueColumnName(name, i, usedNames), fieldType ?? typeof(byte[]));
				if (!column.ColumnName.Equals(name, StringComparison.Ordinal))
				{
					column.ExtendedProperties[GeneratedColumnNameKey] = true;
				}
			}

			var values = new object[reader.FieldCount];
			table.BeginLoadData();
			while (reader.Read())
			{
				for (int i = 0; i < reader.FieldCount; i++)
				{
					if (reader.IsDBNull(i))
					{
						values[i] = DBNull.Value;
					}
					else if (isUserDefinedType[i])
					{
						values[i] = reader.GetSqlBytes(i).Value;
					}
					else
					{
						values[i] = reader.GetValue(i);
					}
				}

				table.LoadDataRow(values, true);
			}
			table.EndLoadData();

			return table;
		}

		private static string MakeUniqueColumnName(string name, int ordinal, HashSet<string> usedNames)
		{
			var baseName = string.IsNullOrEmpty(name) ? $"Column{ordinal + 1}" : name;
			var candidate = baseName;
			var suffix = 2;

			while (!usedNames.Add(candidate))
			{
				candidate = $"{baseName}_{suffix++}";
			}

			return candidate;
		}

		private static SqlParameter NameParameter(string parameterName, string value)
		{
			return new SqlParameter(parameterName, SqlDbType.NVarChar, 4000) { Value = value };
		}
		#endregion

		#region Execute SQL Object

		#region Database
		public IEnumerable<string> SelectDatabaseNames()
		{
			return Select("SELECT name FROM sys.databases ORDER BY name").Field("name").ToList();
		}
		#endregion

		#region Object Names
		// 개체 종류별 sys.objects.type. 목록 조회와 캐시(한 번에 조회)가 같은 기준을 쓴다.
		private const string TableTypes = "'U'";
		private const string ViewTypes = "'V'";
		private const string FunctionTypes = "'FN', 'IF', 'TF', 'FS', 'FT'";
		private const string ProcedureTypes = "'P', 'PC', 'RF', 'X'";

		/// <summary>
		/// 개체 목록 조회. dbo 개체가 먼저 오고, 같은 스키마 안에서는 서버 정렬 규칙을 따른다.
		/// 예전에는 INFORMATION_SCHEMA 뷰로 읽었는데, 개체가 수만 개인 DB에서는 카탈로그 뷰(sys.objects)보다 눈에 띄게 느렸다.
		/// </summary>
		private static string ObjectNamesQuery(string types, bool withType = false) => $@"
SELECT {(withType ? "o.type, " : string.Empty)}s.name, o.name
FROM sys.objects o
JOIN sys.schemas s ON s.schema_id = o.schema_id
WHERE o.type IN ({types})
ORDER BY CASE WHEN s.name = 'dbo' THEN 0 ELSE 1 END, s.name, o.name";

		/// <summary>
		/// (스키마, 이름)을 표시 이름으로 읽는다. 예전에는 스키마를 무시해서 dbo가 아닌 개체는 목록에만 있고 열 수는 없었다.
		/// DataTable을 거치지 않고 바로 읽는다(수만 행).
		/// </summary>
		private List<string> SelectObjectNames(string types)
		{
			using var connection = OpenConnection();
			using var command = new SqlCommand(ObjectNamesQuery(types), connection);
			using var reader = command.ExecuteReader();

			var names = new List<string>();
			while (reader.Read())
			{
				names.Add(SqlObjectName.Display(reader.GetString(0), reader.GetString(1)));
			}

			return names;
		}

		public IEnumerable<string> SelectTableNames() => SelectObjectNames(TableTypes);

		// 예전에는 ORDER BY가 없어 뷰 목록 순서가 들쭉날쭉했다.
		public IEnumerable<string> SelectViewNames() => SelectObjectNames(ViewTypes);

		public IEnumerable<string> SelectFunctionNames() => SelectObjectNames(FunctionTypes);

		public IEnumerable<string> SelectProcedureNames() => SelectObjectNames(ProcedureTypes);

		/// <summary>
		/// 네 종류의 개체 이름을 한 번에 읽는다(자동완성/참조 분석/Quick Open 캐시). 예전에는 네 번 왕복했다.
		/// </summary>
		public ObjectNames SelectAllObjectNames()
		{
			using var connection = OpenConnection();
			using var command = new SqlCommand(ObjectNamesQuery($"{TableTypes}, {ViewTypes}, {FunctionTypes}, {ProcedureTypes}", withType: true), connection);
			using var reader = command.ExecuteReader();

			List<string> tables = [];
			List<string> views = [];
			List<string> functions = [];
			List<string> procedures = [];
			while (reader.Read())
			{
				var name = SqlObjectName.Display(reader.GetString(1), reader.GetString(2));
				switch (reader.GetString(0).Trim())
				{
					case "U":
						tables.Add(name);
						break;
					case "V":
						views.Add(name);
						break;
					case "P" or "PC" or "RF" or "X":
						procedures.Add(name);
						break;
					default:
						functions.Add(name);
						break;
				}
			}

			return new ObjectNames { Tables = tables, Views = views, Functions = functions, Procedures = procedures };
		}
		#endregion

		#region Table

		#region Transaction
		/// <summary>
		/// 그리드에서 바뀐 행만 반영한다. 행 상태(RowState)로 추가/수정/삭제를 구분하고, 수정/삭제는 원래 키 값으로 찾는다.
		/// 예전 방식(조회 시점 사본과 키 비교)은 저장 후에도 사본을 갱신하지 않아 Save를 두 번 누르면 추가한 행이 또 들어갔고,
		/// 계산 컬럼/rowversion까지 넣으려다 저장 자체가 실패했다.
		/// </summary>
		public TableSaveResult SaveTableChanges(TableInfo table, DataTable data)
		{
			if (!table.Exists)
			{
				return TableSaveResult.Fail("테이블 정보를 찾을 수 없습니다.");
			}

			var keyColumns = table.KeyColumns.ToList();
			if (keyColumns.Count == 0)
			{
				return TableSaveResult.Fail("기본키가 없는 테이블은 저장할 수 없습니다.");
			}

			var mappedColumns = new List<(TableColumnInfo Column, DataColumn DataColumn)>();
			foreach (DataColumn dataColumn in data.Columns)
			{
				if (IsGeneratedColumnName(dataColumn))
				{
					return TableSaveResult.Fail($"'{dataColumn.ColumnName}'은(는) 이름이 없거나 겹친 결과 컬럼에 붙인 이름이라 저장할 수 없습니다.");
				}

				var column = table.FindColumn(dataColumn.ColumnName);
				if (column == null)
				{
					return TableSaveResult.Fail($"'{dataColumn.ColumnName}'은(는) {table.Name} 테이블의 컬럼이 아닙니다. 조인이나 별칭이 섞인 결과는 저장할 수 없습니다.");
				}
				mappedColumns.Add((column, dataColumn));
			}

			foreach (var keyColumn in keyColumns)
			{
				if (!mappedColumns.Any(x => x.Column == keyColumn))
				{
					return TableSaveResult.Fail($"기본키 컬럼 '{keyColumn.Name}'이(가) 조회 결과에 없어 저장할 수 없습니다.");
				}
			}

			var changedRows = data.Rows.Cast<DataRow>()
				.Where(x => x.RowState is DataRowState.Added or DataRowState.Modified or DataRowState.Deleted)
				.ToList();

			if (changedRows.Count == 0)
			{
				return TableSaveResult.Ok(0, 0, 0);
			}

			var tableName = table.ObjectName.Quoted;
			var keyMappings = mappedColumns.Where(x => x.Column.IsKey).ToList();

			int insertCount = 0;
			int updateCount = 0;
			int deleteCount = 0;

			using var connection = OpenConnection();
			using var transaction = connection.BeginTransaction();

			try
			{
				foreach (var row in changedRows)
				{
					switch (row.RowState)
					{
						case DataRowState.Added:
							{
								// 값을 비워 둔 컬럼은 빼서 DEFAULT 제약이 적용되게 한다.
								var columns = mappedColumns.Where(x => x.Column.IsWritable && row[x.DataColumn] is not DBNull).ToList();

								using var command = new SqlCommand { Connection = connection, Transaction = transaction };
								if (columns.Count == 0)
								{
									command.CommandText = $"INSERT INTO {tableName} DEFAULT VALUES";
								}
								else
								{
									var names = string.Join(", ", columns.Select(x => SqlObjectName.Quote(x.Column.Name)));
									var values = string.Join(", ", columns.Select((_, i) => $"@v{i}"));
									command.CommandText = $"INSERT INTO {tableName} ({names}) VALUES ({values})";
									for (int i = 0; i < columns.Count; i++)
									{
										command.Parameters.Add(CreateParameter($"@v{i}", columns[i].Column, row[columns[i].DataColumn]));
									}
								}

								command.ExecuteNonQuery();
								insertCount++;
							}
							break;

						case DataRowState.Modified:
							{
								var columns = mappedColumns
									.Where(x => x.Column.IsWritable && !ValueEquals(row[x.DataColumn, DataRowVersion.Original], row[x.DataColumn, DataRowVersion.Current]))
									.ToList();

								if (columns.Count == 0)
								{
									continue;
								}

								using var command = new SqlCommand { Connection = connection, Transaction = transaction };
								var setClause = string.Join(", ", columns.Select((x, i) => $"{SqlObjectName.Quote(x.Column.Name)} = @v{i}"));
								for (int i = 0; i < columns.Count; i++)
								{
									command.Parameters.Add(CreateParameter($"@v{i}", columns[i].Column, row[columns[i].DataColumn, DataRowVersion.Current]));
								}

								command.CommandText = $"UPDATE {tableName} SET {setClause} WHERE {BuildKeyCondition(command, keyMappings, row)}";

								// 다른 사람이 키를 바꾸거나 지운 행이면 수정이 조용히 사라지므로 전체를 되돌린다.
								// NOCOUNT가 켜진 서버에서는 -1이 오므로 0일 때만 판단한다.
								if (command.ExecuteNonQuery() == 0)
								{
									transaction.Rollback();
									return TableSaveResult.Fail($"수정할 행을 찾지 못했습니다(다른 곳에서 바뀌었거나 지워진 행). 다시 조회한 뒤 저장하세요. 키: {DescribeKey(keyMappings, row)}");
								}
								updateCount++;
							}
							break;

						case DataRowState.Deleted:
							{
								using var command = new SqlCommand { Connection = connection, Transaction = transaction };
								command.CommandText = $"DELETE FROM {tableName} WHERE {BuildKeyCondition(command, keyMappings, row)}";
								command.ExecuteNonQuery();
								deleteCount++;
							}
							break;
					}
				}

				transaction.Commit();
				return TableSaveResult.Ok(insertCount, updateCount, deleteCount);
			}
			catch (Exception ex)
			{
				try
				{
					transaction.Rollback();
				}
				catch
				{
					// 연결이 끊긴 경우 롤백도 실패할 수 있다. 원래 오류를 보여준다.
				}

				return TableSaveResult.Fail(ex.Message);
			}
		}

		/// <summary>
		/// 원래 키 값으로 행을 찾는 WHERE 절. 수정 중에 키 컬럼을 바꿔도 원래 행을 찾는다.
		/// </summary>
		private static string BuildKeyCondition(SqlCommand command, List<(TableColumnInfo Column, DataColumn DataColumn)> keyMappings, DataRow row)
		{
			var conditions = new List<string>(keyMappings.Count);
			for (int i = 0; i < keyMappings.Count; i++)
			{
				var (column, dataColumn) = keyMappings[i];
				var original = row[dataColumn, DataRowVersion.Original];
				if (original is DBNull)
				{
					conditions.Add($"{SqlObjectName.Quote(column.Name)} IS NULL");
					continue;
				}

				command.Parameters.Add(CreateParameter($"@k{i}", column, original));
				conditions.Add($"{SqlObjectName.Quote(column.Name)} = @k{i}");
			}
			return string.Join(" AND ", conditions);
		}

		private static string DescribeKey(List<(TableColumnInfo Column, DataColumn DataColumn)> keyMappings, DataRow row)
		{
			return string.Join(", ", keyMappings.Select(x => $"{x.Column.Name}={row[x.DataColumn, DataRowVersion.Original]}"));
		}

		/// <summary>
		/// 값이 NULL이어도 형식이 정해지도록 파라미터 형식을 지정한다. 형식 없는 NULL은 varbinary 컬럼 등에서 변환 오류가 난다.
		/// 문자열은 컬럼 정렬 규칙으로 서버가 변환하도록 NVarChar로 보낸다(클라이언트 코드 페이지 문제 방지).
		/// 크기는 지정하지 않는다. 지정하면 긴 값이 조용히 잘린다.
		/// </summary>
		internal static SqlParameter CreateParameter(string name, TableColumnInfo column, object value)
		{
			var parameter = new SqlParameter(name, value ?? DBNull.Value);

			switch (column.TrueType)
			{
				case SqlDbType.Binary:
				case SqlDbType.VarBinary:
				case SqlDbType.Image:
				case SqlDbType.Timestamp:
					parameter.SqlDbType = SqlDbType.VarBinary;
					break;

				case SqlDbType.Char:
				case SqlDbType.VarChar:
				case SqlDbType.Text:
				case SqlDbType.NChar:
				case SqlDbType.NVarChar:
				case SqlDbType.NText:
				case SqlDbType.Xml:
					parameter.SqlDbType = SqlDbType.NVarChar;
					break;

				case SqlDbType.BigInt:
				case SqlDbType.Bit:
				case SqlDbType.DateTime:
				case SqlDbType.Decimal:
				case SqlDbType.Float:
				case SqlDbType.Int:
				case SqlDbType.Money:
				case SqlDbType.Real:
				case SqlDbType.UniqueIdentifier:
				case SqlDbType.SmallDateTime:
				case SqlDbType.SmallInt:
				case SqlDbType.SmallMoney:
				case SqlDbType.TinyInt:
				case SqlDbType.Date:
				case SqlDbType.Time:
				case SqlDbType.DateTime2:
				case SqlDbType.DateTimeOffset:
					parameter.SqlDbType = column.TrueType;
					break;

				default:
					break;
			}

			return parameter;
		}

		private static bool ValueEquals(object original, object current)
		{
			if (original is byte[] originalBytes && current is byte[] currentBytes)
			{
				return originalBytes.AsSpan().SequenceEqual(currentBytes);
			}

			return Equals(original, current);
		}
		#endregion

		public string GetNewTableQuery(string tableName, IEnumerable<TableColumnInfo> columns)
		{
			var name = SqlObjectName.FromDisplayName(tableName);
			var columnList = columns.ToList();

			var builder = new StringBuilder();
			builder.AppendLine($"CREATE TABLE {name.Quoted} (");
			var columnStrings = columnList.Select(x => $"{SqlObjectName.Quote(x.Name)} {x.TypeString} {(x.IsNotNull ? "NOT NULL" : "NULL")}");
			builder.AppendLine(string.Join("," + Environment.NewLine, columnStrings));
			builder.AppendLine($")");

			// 키 컬럼이 없을 때 빈 PRIMARY KEY ()를 만들면 구문 오류로 테이블 생성 자체가 실패했다.
			var keyColumns = columnList.Where(x => x.IsKey).ToList();
			if (keyColumns.Count > 0)
			{
				builder.AppendLine();
				builder.AppendLine($"ALTER TABLE {name.Quoted}");
				builder.AppendLine($"ADD CONSTRAINT {SqlObjectName.Quote($"XPK_{name.Name}")} PRIMARY KEY NONCLUSTERED (");
				builder.AppendLine(string.Join("," + Environment.NewLine, keyColumns.Select(x => $"{SqlObjectName.Quote(x.Name)} ASC")));
				builder.AppendLine($")");
			}

			return builder.ToString();
		}

		public string MakeTable(string tableName, IEnumerable<TableColumnInfo> columns)
		{
			try
			{
				var columnList = columns.ToList();
				var result = Execute(GetNewTableQuery(tableName, columnList));

				if (result != string.Empty)
				{
					return result;
				}

				foreach (var column in columnList.Where(x => !string.IsNullOrEmpty(x.Description)))
				{
					result = SetDescription(tableName, column.Name, column.Description);
					if (result != string.Empty)
					{
						return result;
					}
				}

				return string.Empty;
			}
			catch (Exception ex)
			{
				return ex.Message;
			}
		}

		public TableInfo GetTableInfo(string tableName)
		{
			return GetTableInfo(SqlObjectName.FromDisplayName(tableName));
		}

		/// <summary>
		/// 컬럼/기본키/설명을 한 번에 읽는다.
		/// 개체 ID로 찾으므로 스키마가 다른 같은 이름의 테이블 컬럼이 섞이지 않는다(예전에는 TABLE_NAME만으로 찾아 섞였다).
		/// 사용자 테이블만 찾는다(뷰나 테이블 반환 함수는 저장 대상이 아니다). 없으면 컬럼이 빈 TableInfo를 돌려준다.
		/// </summary>
		public TableInfo GetTableInfo(SqlObjectName tableName)
		{
			const string query = @"
DECLARE @id INT = OBJECT_ID(@name, 'U');

SELECT OBJECT_NAME(@id) AS TABLE_NAME, DB_NAME() AS TABLE_CATALOG, OBJECT_SCHEMA_NAME(@id) AS TABLE_SCHEMA;

SELECT c.COLUMN_NAME, c.DATA_TYPE, c.CHARACTER_MAXIMUM_LENGTH, c.NUMERIC_PRECISION, c.NUMERIC_SCALE, c.DATETIME_PRECISION, c.IS_NULLABLE,
	COLUMNPROPERTY(@id, c.COLUMN_NAME, 'IsIdentity') AS IS_IDENTITY,
	COLUMNPROPERTY(@id, c.COLUMN_NAME, 'IsComputed') AS IS_COMPUTED
FROM INFORMATION_SCHEMA.COLUMNS c
WHERE @id IS NOT NULL AND c.TABLE_SCHEMA = OBJECT_SCHEMA_NAME(@id) AND c.TABLE_NAME = OBJECT_NAME(@id)
ORDER BY c.ORDINAL_POSITION;

SELECT col.name AS COLUMN_NAME
FROM sys.indexes i
JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
JOIN sys.columns col ON col.object_id = ic.object_id AND col.column_id = ic.column_id
WHERE i.object_id = @id AND i.is_primary_key = 1
ORDER BY ic.key_ordinal;

SELECT col.name AS COLUMN_NAME, CONVERT(NVARCHAR(4000), ep.value) AS DESCRIPTION
FROM sys.extended_properties ep
JOIN sys.columns col ON ep.major_id = col.object_id AND ep.minor_id = col.column_id
WHERE ep.class = 1 AND ep.major_id = @id AND ep.name = 'MS_Description';";

			using var connection = OpenConnection();
			using var command = new SqlCommand(query, connection);
			command.Parameters.Add(NameParameter("@name", tableName.Quoted));
			using var reader = command.ExecuteReader();

			var name = tableName.Name;
			var catalog = string.Empty;
			var schema = tableName.Schema;
			if (reader.Read())
			{
				name = reader["TABLE_NAME"] as string ?? name;
				catalog = reader["TABLE_CATALOG"] as string ?? string.Empty;
				schema = reader["TABLE_SCHEMA"] as string ?? schema;
			}

			var columns = new List<TableColumnInfo>();
			reader.NextResult();
			while (reader.Read())
			{
				var maxLength = reader["CHARACTER_MAXIMUM_LENGTH"] is DBNull ? string.Empty : Convert.ToString(reader["CHARACTER_MAXIMUM_LENGTH"]) ?? string.Empty;
				if (string.IsNullOrEmpty(maxLength))
				{
					maxLength = $"{reader["NUMERIC_PRECISION"]},{reader["NUMERIC_SCALE"]}";
				}
				if (maxLength == "," || maxLength.EndsWith(','))
				{
					// float/real은 소수 자릿수가 없다. 길이를 비워 둬야 float(53,) 같은 형식이 만들어지지 않는다.
					maxLength = string.Empty;
				}

				columns.Add(new TableColumnInfo(
					reader["COLUMN_NAME"] as string ?? string.Empty,
					reader["DATA_TYPE"] as string ?? string.Empty,
					maxLength,
					(reader["IS_NULLABLE"] as string ?? string.Empty) == "NO")
				{
					IsIdentity = reader["IS_IDENTITY"] is not DBNull && Convert.ToInt32(reader["IS_IDENTITY"]) == 1,
					IsComputed = reader["IS_COMPUTED"] is not DBNull && Convert.ToInt32(reader["IS_COMPUTED"]) == 1,
					DateTimePrecision = reader["DATETIME_PRECISION"] is DBNull ? null : Convert.ToInt32(reader["DATETIME_PRECISION"])
				});
			}

			reader.NextResult();
			while (reader.Read())
			{
				var column = columns.Find(x => x.Name.Equals(reader["COLUMN_NAME"] as string, StringComparison.Ordinal));
				if (column != null)
				{
					column.IsKey = true;
				}
			}

			reader.NextResult();
			while (reader.Read())
			{
				var column = columns.Find(x => x.Name.Equals(reader["COLUMN_NAME"] as string, StringComparison.Ordinal));
				if (column != null)
				{
					column.Description = reader["DESCRIPTION"] as string ?? string.Empty;
				}
			}

			return new TableInfo(name, catalog, schema, columns);
		}

		/// <summary>
		/// 기본키 컬럼 이름(키 순서대로).
		/// </summary>
		public IEnumerable<string> GetTablePrimaryKeyNames(string tableName)
		{
			return GetTableInfo(tableName).KeyColumns.Select(x => x.Name).ToList();
		}

		/// <summary>
		/// 테이블 이름 변경. 스키마는 바꾸지 않는다.
		/// </summary>
		public string Rename(string source, string destination)
		{
			return RenameObject(TreeNodeType.TableNode, source, destination);
		}
		#endregion

		#region Table Column
		public string RenameColumn(string tableName, string sourceColumnName, string destinationColumnName)
		{
			var table = SqlObjectName.FromDisplayName(tableName);
			return Execute("EXEC sp_rename @objname, @newname, 'COLUMN'",
				NameParameter("@objname", $"{table.Quoted}.{SqlObjectName.Quote(sourceColumnName)}"),
				NameParameter("@newname", destinationColumnName));
		}

		public string AddColumn(string tableName, string columnName, string dataTypeString, string? description = null, bool? isNotNull = null)
		{
			var table = SqlObjectName.FromDisplayName(tableName);
			var query = $"ALTER TABLE {table.Quoted} ADD {SqlObjectName.Quote(columnName)} {dataTypeString}";
			if (isNotNull != null)
			{
				query += isNotNull.Value ? " NOT NULL" : " NULL";
			}
			var result = Execute(query);

			if (result != string.Empty)
			{
				return result;
			}

			if (!string.IsNullOrEmpty(description))
			{
				result = SetDescription(tableName, columnName, description);
			}

			return result;
		}

		public string DropColumn(string tableName, string columnName)
		{
			var table = SqlObjectName.FromDisplayName(tableName);
			return Execute($"ALTER TABLE {table.Quoted} DROP COLUMN {SqlObjectName.Quote(columnName)}");
		}

		/// <summary>
		/// null로 넘긴 항목은 바꾸지 않는다. 이름은 실제로 달라졌을 때만 바꾼다.
		/// </summary>
		public string ModifyColumn(string tableName, string sourceColumnName, string? destinationColumnName = null, string? dataTypeString = null, string? description = null, bool? isNotNull = null)
		{
			var result = string.Empty;
			if (description != null)
			{
				result = SetDescription(tableName, sourceColumnName, description);
			}
			if (result != string.Empty)
			{
				return result;
			}

			if (dataTypeString != null)
			{
				var table = SqlObjectName.FromDisplayName(tableName);
				var query = $"ALTER TABLE {table.Quoted} ALTER COLUMN {SqlObjectName.Quote(sourceColumnName)} {dataTypeString}";
				if (isNotNull != null)
				{
					query += isNotNull.Value ? " NOT NULL" : " NULL";
				}
				result = Execute(query);
			}
			if (result != string.Empty)
			{
				return result;
			}

			if (!string.IsNullOrEmpty(destinationColumnName) && !destinationColumnName.Equals(sourceColumnName, StringComparison.Ordinal))
			{
				result = RenameColumn(tableName, sourceColumnName, destinationColumnName);
			}

			return result;
		}
		#endregion

		#region Constraint
		/// <summary>
		/// 기본키를 참조하는 외래키만 고른다. UNIQUE 키를 참조하는 외래키는 기본키를 바꿔도 남는다.
		/// 예전에는 이 테이블을 참조하는 외래키를 모두 골라, 기본키를 바꾸면 UNIQUE 키를 참조하던 외래키까지 지웠다.
		/// </summary>
		private const string PrimaryKeyForeignKeyCondition = "fk.key_index_id = (SELECT i.index_id FROM sys.indexes i WHERE i.object_id = fk.referenced_object_id AND i.is_primary_key = 1)";

		/// <summary>
		/// 이 테이블의 기본키를 참조하는 외래키 목록(참조하는 테이블.제약조건 이름).
		/// 기본키를 바꾸려면 이 외래키들을 지워야 하므로 호출부에서 먼저 확인을 받는다.
		/// </summary>
		public List<string> GetReferencingForeignKeys(string tableName)
		{
			var table = SqlObjectName.FromDisplayName(tableName);
			var result = Select($@"
SELECT QUOTENAME(OBJECT_SCHEMA_NAME(fk.parent_object_id)) + '.' + QUOTENAME(OBJECT_NAME(fk.parent_object_id)) + ' (' + fk.name + ')' AS Name
FROM sys.foreign_keys fk
WHERE fk.referenced_object_id = OBJECT_ID(@name) AND {PrimaryKeyForeignKeyCondition}
ORDER BY Name", NameParameter("@name", table.Quoted));

			return result.Field("Name").ToList();
		}

		/// <summary>
		/// 테이블의 기본키를 새로 지정한다(기존 PK가 있으면 지우고 만든다). 컬럼이 없으면 PK만 지운다.
		/// 이 테이블의 기본키를 참조하는 외래키는 삭제된다(다시 만들지 않는다). 호출 전에 GetReferencingForeignKeys로 확인을 받을 것.
		/// 외래키 삭제 → PK 삭제 → PK 생성을 한 트랜잭션으로 한다. 예전에는 따로 실행해서, 새 PK를 만들다 실패하면
		/// (NULL 허용 컬럼, 중복 값 등) 기존 PK와 외래키만 지워진 채 남아 그리드 저장도 할 수 없게 됐다.
		/// </summary>
		/// <param name="clustered">null이면 기존 PK의 클러스터형 여부를 그대로 따른다. 예전에는 항상 NONCLUSTERED로 바꿔 버렸다.</param>
		/// <returns>성공 시 빈 문자열, 실패 시 오류 메시지(아무것도 바뀌지 않는다)</returns>
		public string SetPrimaryKey(string tableName, IEnumerable<string> columnNames, bool? clustered = null)
		{
			var table = SqlObjectName.FromDisplayName(tableName);
			var columns = columnNames?.Select(x => x.Trim()).Where(x => x.Length > 0).ToList() ?? [];

			try
			{
				using var connection = OpenConnection();
				using var transaction = connection.BeginTransaction();
				try
				{
					SqlCommand Command(string text)
					{
						var command = new SqlCommand(text, connection, transaction);
						command.Parameters.Add(NameParameter("@name", table.Quoted));
						return command;
					}

					bool isClustered;
					using (var command = Command("SELECT type_desc FROM sys.indexes WHERE object_id = OBJECT_ID(@name) AND is_primary_key = 1"))
					{
						isClustered = clustered ?? string.Equals(command.ExecuteScalar() as string, "CLUSTERED", StringComparison.OrdinalIgnoreCase);
					}

					var foreignKeys = new List<(string Name, string Table)>();
					using (var command = Command($@"
SELECT fk.name, QUOTENAME(OBJECT_SCHEMA_NAME(fk.parent_object_id)) + '.' + QUOTENAME(OBJECT_NAME(fk.parent_object_id))
FROM sys.foreign_keys fk
WHERE fk.referenced_object_id = OBJECT_ID(@name) AND {PrimaryKeyForeignKeyCondition}"))
					using (var reader = command.ExecuteReader())
					{
						while (reader.Read())
						{
							foreignKeys.Add((reader.GetString(0), reader.GetString(1)));
						}
					}

					foreach (var (name, referencingTable) in foreignKeys)
					{
						using var command = Command($"ALTER TABLE {referencingTable} DROP CONSTRAINT {SqlObjectName.Quote(name)}");
						command.ExecuteNonQuery();
					}

					string? primaryKeyName;
					using (var command = Command("SELECT name FROM sys.key_constraints WHERE [type] = 'PK' AND parent_object_id = OBJECT_ID(@name)"))
					{
						primaryKeyName = command.ExecuteScalar() as string;
					}

					if (!string.IsNullOrEmpty(primaryKeyName))
					{
						using var command = Command($"ALTER TABLE {table.Quoted} DROP CONSTRAINT {SqlObjectName.Quote(primaryKeyName)}");
						command.ExecuteNonQuery();
					}

					if (columns.Count > 0)
					{
						var keyList = string.Join(", ", columns.Select(x => $"{SqlObjectName.Quote(x)} ASC"));
						using var command = Command($"ALTER TABLE {table.Quoted} ADD CONSTRAINT {SqlObjectName.Quote($"XPK_{table.Name}")} PRIMARY KEY {(isClustered ? "CLUSTERED" : "NONCLUSTERED")} ({keyList})");
						command.ExecuteNonQuery();
					}

					transaction.Commit();
					return string.Empty;
				}
				catch
				{
					try
					{
						transaction.Rollback();
					}
					catch
					{
						// 연결이 끊겼으면 서버가 되돌린다. 원래 오류를 보여준다.
					}
					throw;
				}
			}
			catch (Exception ex)
			{
				return ex.Message;
			}
		}
		#endregion

		#region Description
		/// <summary>
		/// 컬럼 설명(MS_Description)을 넣거나 바꾼다.
		/// 값과 이름은 파라미터로 넘긴다. 예전에는 문자열에 그대로 넣어 따옴표가 들어간 설명을 저장하지 못했고, 스키마도 dbo로 고정이었다.
		/// </summary>
		public string SetDescription(string tableName, string columnName, string description, string descriptionName = "MS_Description")
		{
			var table = SqlObjectName.FromDisplayName(tableName);

			const string query = @"
IF EXISTS (
	SELECT 1 FROM sys.extended_properties ep
	JOIN sys.columns c ON ep.major_id = c.object_id AND ep.minor_id = c.column_id
	WHERE ep.class = 1 AND ep.major_id = OBJECT_ID(@table) AND c.name = @column AND ep.name = @propertyName)
	EXEC sp_updateextendedproperty @name = @propertyName, @value = @value,
		@level0type = N'SCHEMA', @level0name = @schema, @level1type = N'TABLE', @level1name = @tableName, @level2type = N'COLUMN', @level2name = @column;
ELSE
	EXEC sp_addextendedproperty @name = @propertyName, @value = @value,
		@level0type = N'SCHEMA', @level0name = @schema, @level1type = N'TABLE', @level1name = @tableName, @level2type = N'COLUMN', @level2name = @column;";

			return Execute(query,
				NameParameter("@table", table.Quoted),
				NameParameter("@schema", table.Schema),
				NameParameter("@tableName", table.Name),
				NameParameter("@column", columnName),
				NameParameter("@propertyName", descriptionName),
				new SqlParameter("@value", SqlDbType.NVarChar, 4000) { Value = description ?? string.Empty });
		}
		#endregion

		#region Programmable Object (View / Function / Procedure)
		public static string GetObjectKeyword(TreeNodeType type) => type switch
		{
			TreeNodeType.TableNode => "TABLE",
			TreeNodeType.ViewNode => "VIEW",
			TreeNodeType.FunctionNode => "FUNCTION",
			TreeNodeType.ProcedureNode => "PROCEDURE",
			_ => string.Empty
		};

		/// <summary>
		/// 새 이름에 스키마가 없으면 원본 스키마를 따른다.
		/// </summary>
		private static SqlObjectName ResolveNewName(SqlObjectName source, string newName)
		{
			var parsed = SqlObjectName.Parse(newName);
			return string.IsNullOrEmpty(parsed.Schema) ? parsed with { Schema = source.Schema } : parsed;
		}

		public string GetObjectDefinition(SqlObjectName name)
		{
			return Scalar("SELECT OBJECT_DEFINITION(OBJECT_ID(@name))", NameParameter("@name", name.Quoted)) as string ?? string.Empty;
		}

		/// <summary>
		/// 트리/탭에 표시된 이름으로 정의문을 가져온다. dbo가 아닌 개체는 schema.name으로 표시되므로 그대로 찾을 수 있다.
		/// </summary>
		public string GetObject(string objectName)
		{
			return GetObjectDefinition(SqlObjectName.FromDisplayName(objectName));
		}

		/// <summary>
		/// 정의문과, 만들 때의 ANSI_NULLS/QUOTED_IDENTIFIER 설정. 없는 개체면 null, 암호화된 개체는 Definition이 빈 문자열.
		/// </summary>
		public SqlModuleDefinition? GetModuleDefinition(SqlObjectName name)
		{
			using var connection = OpenConnection();
			return ReadModuleDefinition(connection, null, name);
		}

		private static SqlModuleDefinition? ReadModuleDefinition(SqlConnection connection, SqlTransaction? transaction, SqlObjectName name)
		{
			using var command = new SqlCommand("SELECT definition, uses_ansi_nulls, uses_quoted_identifier FROM sys.sql_modules WHERE object_id = OBJECT_ID(@name)", connection, transaction);
			command.Parameters.Add(NameParameter("@name", name.Quoted));
			using var reader = command.ExecuteReader();
			if (!reader.Read())
			{
				return null;
			}

			return new SqlModuleDefinition(
				reader.IsDBNull(0) ? string.Empty : reader.GetString(0),
				reader.IsDBNull(1) || reader.GetBoolean(1),
				reader.IsDBNull(2) || reader.GetBoolean(2));
		}

		/// <summary>
		/// 개체를 만들 때와 같은 설정으로 맞춘다. SqlClient 기본값(둘 다 ON)으로 다시 만들면 = NULL 비교나 큰따옴표 문자열의 뜻이 바뀐다.
		/// SET QUOTED_IDENTIFIER는 구문을 읽을 때 적용되므로 정의문과 다른 명령으로 먼저 보낸다.
		/// </summary>
		private static void ApplyModuleSettings(SqlConnection connection, SqlTransaction transaction, SqlModuleDefinition module)
		{
			using var command = new SqlCommand($"SET ANSI_NULLS {(module.UsesAnsiNulls ? "ON" : "OFF")}; SET QUOTED_IDENTIFIER {(module.UsesQuotedIdentifier ? "ON" : "OFF")};", connection, transaction);
			command.ExecuteNonQuery();
		}

		/// <summary>
		/// 정의문의 머리 이름만 바꿔 새 개체를 만든다(원본의 ANSI_NULLS/QUOTED_IDENTIFIER 설정 유지).
		/// 예전에는 서버에서 REPLACE('CREATE PROCEDURE [dbo].[원본]', ...)로 바꿔, 머리 모양이 조금만 달라도(dbo.x, PROC, 대소문자)
		/// 원본 정의를 그대로 실행해 실패했고, sp_rename된 개체는 옛 이름의 개체를 조용히 다시 만들었다.
		/// </summary>
		public string CopyObject(TreeNodeType type, string sourceName, string destinationName)
		{
			if (type is not (TreeNodeType.ViewNode or TreeNodeType.FunctionNode or TreeNodeType.ProcedureNode))
			{
				return "복제를 지원하지 않는 항목입니다.";
			}

			try
			{
				var source = SqlObjectName.FromDisplayName(sourceName);
				var destination = ResolveNewName(source, destinationName);

				using var connection = OpenConnection();
				using var transaction = connection.BeginTransaction();
				try
				{
					var module = ReadModuleDefinition(connection, transaction, source);
					if (module == null || module.Definition.Length == 0)
					{
						transaction.Rollback();
						return $"'{source.DisplayName}'의 정의를 읽지 못했습니다. 없는 개체이거나, 암호화되었거나, 권한이 없습니다.";
					}

					var createStatement = SqlScript.ReplaceObjectName(module.Definition, destination);
					if (createStatement == null)
					{
						transaction.Rollback();
						return $"'{source.DisplayName}'의 정의에서 CREATE 구문을 찾지 못했습니다.";
					}

					ApplyModuleSettings(connection, transaction, module);
					using (var create = new SqlCommand(createStatement, connection, transaction))
					{
						create.ExecuteNonQuery();
					}

					transaction.Commit();
					return string.Empty;
				}
				catch
				{
					RollbackQuietly(transaction);
					throw;
				}
			}
			catch (Exception ex)
			{
				return ex.Message;
			}
		}

		/// <summary>
		/// 이름 변경. 테이블은 sp_rename만, 프로시저/함수/뷰는 sp_rename 뒤에 정의문 머리를 새 이름으로 맞춰 ALTER한다(한 트랜잭션).
		/// - sp_rename만 하면 정의문(sys.sql_modules)에 옛 이름이 남아(MS 문서에 명시된 동작) 나중에 열어서 저장하면 옛 이름으로 ALTER가 나갔다.
		/// - 새 이름으로 만들고 원본을 지우는 방식은 권한(GRANT), 확장 속성, 뷰의 인덱스와 INSTEAD OF 트리거가 모두 사라졌다.
		///   sp_rename + ALTER는 개체가 그대로라(object_id 유지) 이것들이 남는다.
		/// - 인덱스가 있는 뷰는 ALTER VIEW가 인덱스를 모두 지우므로 머리를 고치지 않는다(편집기는 열 때 실제 이름으로 고쳐 보여준다).
		/// - 암호화된 개체는 정의를 읽을 수 없어 sp_rename만 한다.
		/// </summary>
		public string RenameObject(TreeNodeType type, string sourceName, string newName)
		{
			try
			{
				var source = SqlObjectName.FromDisplayName(sourceName);
				var destination = ResolveNewName(source, newName);

				if (!destination.Schema.Equals(source.Schema, StringComparison.OrdinalIgnoreCase))
				{
					return "이름 변경으로 스키마는 바꿀 수 없습니다.";
				}

				var keyword = GetObjectKeyword(type);
				if (keyword.Length == 0)
				{
					return "이름 변경을 지원하지 않는 항목입니다.";
				}

				try
				{
					RenameObjectCore(type, source, destination, fixHeader: true);
				}
				catch (HeaderUpdateAbortedException)
				{
					// 머리 고치기 실패가 트랜잭션 전체를 끝내 버렸으면(XACT_ABORT, 교착 등) 이름만 다시 바꾼다.
					RenameObjectCore(type, source, destination, fixHeader: false);
				}

				return string.Empty;
			}
			catch (Exception ex)
			{
				return ex.Message;
			}
		}

		/// <summary>
		/// 정의문 머리를 고치다 실패했고, 그 실패로 트랜잭션까지 끝나 이름 변경 전체가 되돌려졌다.
		/// </summary>
		private sealed class HeaderUpdateAbortedException(Exception inner) : Exception(inner.Message, inner);

		private void RenameObjectCore(TreeNodeType type, SqlObjectName source, SqlObjectName destination, bool fixHeader)
		{
			using var connection = OpenConnection();
			using var transaction = connection.BeginTransaction();
			try
			{
				var module = type == TreeNodeType.TableNode || !fixHeader ? null : ReadModuleDefinition(connection, transaction, source);

				using (var rename = new SqlCommand("EXEC sp_rename @objname, @newname, 'OBJECT'", connection, transaction))
				{
					rename.Parameters.Add(NameParameter("@objname", source.Quoted));
					rename.Parameters.Add(NameParameter("@newname", destination.Name));
					rename.ExecuteNonQuery();
				}

				if (module is { Definition.Length: > 0 } && !(type == TreeNodeType.ViewNode && HasIndexes(connection, transaction, destination)))
				{
					var alterStatement = SqlScript.ReplaceObjectName(module.Definition, destination, asAlter: true);
					if (alterStatement != null)
					{
						// 본문이 지금 스키마와 맞지 않아(지운 컬럼을 참조하는 등) ALTER가 실패해도 이름은 바꾼다.
						// 머리에 옛 이름이 남지만 편집기는 열 때 실제 이름으로 고쳐 보여준다.
						transaction.Save("RenameHeader");
						try
						{
							ApplyModuleSettings(connection, transaction, module);
							using var alter = new SqlCommand(alterStatement, connection, transaction);
							alter.ExecuteNonQuery();
						}
						catch (SqlException headerError)
						{
							try
							{
								transaction.Rollback("RenameHeader");
							}
							catch (Exception)
							{
								throw new HeaderUpdateAbortedException(headerError);
							}
						}
					}
				}

				transaction.Commit();
			}
			catch
			{
				RollbackQuietly(transaction);
				throw;
			}
		}

		private static bool HasIndexes(SqlConnection connection, SqlTransaction transaction, SqlObjectName name)
		{
			using var command = new SqlCommand("SELECT COUNT(*) FROM sys.indexes WHERE object_id = OBJECT_ID(@name) AND index_id > 0", connection, transaction);
			command.Parameters.Add(NameParameter("@name", name.Quoted));
			return Convert.ToInt32(command.ExecuteScalar()) > 0;
		}

		private static void RollbackQuietly(SqlTransaction transaction)
		{
			try
			{
				transaction.Rollback();
			}
			catch
			{
				// 연결이 끊겼으면 서버가 되돌린다. 원래 오류를 보여준다.
			}
		}

		/// <summary>
		/// 예전에는 IF OBJECT_ID('[dbo].[x]', 'FN') 조건을 걸어, 테이블 반환 함수나 dbo가 아닌 개체는
		/// 실제로는 지우지 않으면서 성공으로 보고했다. 이제 그대로 DROP하고 실패하면 오류를 돌려준다.
		/// </summary>
		public string RemoveObject(TreeNodeType type, string name)
		{
			var keyword = GetObjectKeyword(type);
			if (type is not (TreeNodeType.ViewNode or TreeNodeType.FunctionNode or TreeNodeType.ProcedureNode))
			{
				return "삭제를 지원하지 않는 항목입니다.";
			}

			return Execute($"DROP {keyword} {SqlObjectName.FromDisplayName(name).Quoted}");
		}
		#endregion

		#endregion

		#region Query Generate
		public string GetMergeQuery(string tableName)
		{
			var table = GetTableInfo(tableName);
			var name = table.ObjectName.Quoted;
			var columns = table.Columns.Where(x => x.IsWritable || x.IsKey).ToList();
			var keyNames = table.KeyColumns.Select(x => x.Name).ToList();
			var nonKeyColumns = columns.Where(x => !x.IsKey && x.IsWritable).ToList();

			var columnNameSequence = string.Join(", ", columns.Select(x => SqlObjectName.Quote(x.Name)));
			var parameterSequence = string.Join(", ", columns.Select(x => $"@{x.Name}"));
			var keyCondition = string.Join(" and ", keyNames.Select(x => $"target.{SqlObjectName.Quote(x)} = @{x}"));
			var updateSet = string.Join(", ", nonKeyColumns.Select(x => $"{SqlObjectName.Quote(x.Name)} = @{x.Name}"));
			var insertColumns = columns.Where(x => x.IsWritable).ToList();

			var builder = new StringBuilder();
			builder.AppendLine($"MERGE {name} AS target");
			builder.AppendLine($"USING ( VALUES ( {parameterSequence} ) )");
			builder.AppendLine($"AS source ( {columnNameSequence} )");
			builder.AppendLine($"ON ( {keyCondition} )");
			builder.AppendLine($"WHEN MATCHED AND @vi_act = 'd' THEN");
			builder.AppendLine($"	DELETE");
			if (nonKeyColumns.Count > 0)
			{
				builder.AppendLine($"WHEN MATCHED THEN");
				builder.AppendLine($"	UPDATE SET");
				builder.AppendLine($"	{updateSet}");
			}
			builder.AppendLine($"WHEN NOT MATCHED THEN");
			builder.AppendLine($"	INSERT ( {string.Join(", ", insertColumns.Select(x => SqlObjectName.Quote(x.Name)))} )");
			builder.AppendLine($"	VALUES ( {string.Join(", ", insertColumns.Select(x => $"@{x.Name}"))} );");

			return builder.ToString();
		}

		public string GetCreateTableQuery(string tableName)
		{
			var table = GetTableInfo(tableName);
			var name = table.ObjectName.Quoted;

			var builder = new StringBuilder();
			builder.AppendLine($"CREATE TABLE {name}");
			builder.AppendLine("(");
			// 예전에는 IsKey로 NULL 여부를 정해 실제 NOT NULL 컬럼이 NULL로 나왔다.
			builder.AppendLine(string.Join("," + Environment.NewLine, table.Columns.Select(column => $"	{SqlObjectName.Quote(column.Name)} {column.ToTypeString()} {(column.IsNotNull ? "NOT NULL" : "NULL")}")));
			builder.AppendLine(")");
			builder.AppendLine("go");

			var keyColumns = table.KeyColumns.ToList();
			if (keyColumns.Count > 0)
			{
				builder.AppendLine();
				builder.AppendLine($"ALTER TABLE {name}");
				builder.AppendLine($"ADD CONSTRAINT {SqlObjectName.Quote($"XPK_{table.Name}")} PRIMARY KEY NONCLUSTERED (");
				builder.AppendLine(string.Join(", ", keyColumns.Select(x => $"{SqlObjectName.Quote(x.Name)} ASC")));
				builder.AppendLine(")");
				builder.AppendLine("go");
			}

			return builder.ToString();
		}

		/// <summary>
		/// 두 테이블에 공통으로 있는 컬럼만 이름으로 맞춰 복사한다.
		/// 예전에는 양쪽 컬럼 목록을 각자 나열해, 컬럼 순서나 구성이 다르면 엉뚱한 컬럼에 값이 들어갔다.
		/// </summary>
		public string GetCopyDataQuery(string sourceTableName, string destinationTableName)
		{
			var sourceTable = GetTableInfo(sourceTableName);
			var destinationTable = GetTableInfo(destinationTableName);

			var columns = destinationTable.Columns
				.Where(x => x.IsWritable && sourceTable.FindColumn(x.Name) != null)
				.Select(x => SqlObjectName.Quote(x.Name))
				.ToList();

			if (columns.Count == 0)
			{
				return $"-- {sourceTableName}와(과) {destinationTableName}에 공통 컬럼이 없습니다.";
			}

			var columnSequence = string.Join(", ", columns);

			var builder = new StringBuilder();
			builder.AppendLine($"INSERT INTO {destinationTable.ObjectName.Quoted}");
			builder.AppendLine($"({columnSequence})");
			builder.AppendLine($"SELECT {columnSequence}");
			builder.AppendLine($"FROM {sourceTable.ObjectName.Quoted}");

			return builder.ToString();
		}

		/// <summary>
		/// 여러 SQL 쿼리를 실행하고 모든 결과셋과 메시지를 반환(F5, 테이블 탭 조회).
		/// GO로 나뉜 배치는 같은 연결에서 순서대로 실행하고, 실패하면 거기서 멈춘다.
		/// 시간 제한 없이 실행하고 취소 토큰으로 멈춘다. 끝났을 때 열린 트랜잭션은 롤백하고 RolledBackTransactionCount에 남긴다.
		/// </summary>
		public MultipleQueryResult ExecuteMultipleQueries(string query, CancellationToken cancellationToken = default)
		{
			var results = new MultipleQueryResult();
			var batches = SqlScript.SplitBatches(query);
			if (batches.Count == 0)
			{
				return results;
			}

			var index = 0;
			SqlConnection? connection = null;
			try
			{
				connection = new SqlConnection(GetConnectionString());

				connection.InfoMessage += (sender, e) =>
				{
					foreach (SqlError error in e.Errors)
					{
						results.Messages.Add(error.Message);
					}
				};

				connection.Open();

				for (; index < batches.Count; index++)
				{
					cancellationToken.ThrowIfCancellationRequested();

					using var command = CreateUserCommand(batches[index], connection);
					using var registration = cancellationToken.Register(static state => ((SqlCommand)state!).Cancel(), command);
					using var reader = command.ExecuteReader();

					do
					{
						if (reader.FieldCount == 0)
						{
							continue;
						}

						results.Tables.Add(ReadTable(reader));
					} while (reader.NextResult());

					if (reader.RecordsAffected > 0)
					{
						results.RecordsAffected += reader.RecordsAffected;
					}
				}
			}
			catch (Exception ex)
			{
				results.IsCancelled = cancellationToken.IsCancellationRequested;
				var message = results.IsCancelled ? CancelledMessage : ex.Message;
				results.ErrorMessage = batches.Count > 1 && index < batches.Count ? $"[배치 {index + 1}/{batches.Count}] {message}" : message;
			}
			finally
			{
				results.RolledBackTransactionCount = RollbackOpenTransactions(connection);
				connection?.Dispose();
			}

			return results;
		}
		#endregion
	}

	/// <summary>
	/// 여러 쿼리 실행 결과를 담는 클래스
	/// </summary>
	public class MultipleQueryResult
	{
		public List<DataTable> Tables { get; set; } = new();
		public List<string> Messages { get; set; } = new();
		public string ErrorMessage { get; set; } = string.Empty;
		public int RecordsAffected { get; set; }

		/// <summary>
		/// 취소 토큰으로 멈췄는지. ErrorMessage에도 취소 안내가 들어 있다.
		/// </summary>
		public bool IsCancelled { get; set; }

		/// <summary>
		/// 실행이 끝났을 때 열려 있어 롤백한 트랜잭션 수준(@@TRANCOUNT). 0이면 없었고, -1이면 정리하지 못했다.
		/// </summary>
		public int RolledBackTransactionCount { get; set; }

		/// <summary>
		/// 트랜잭션을 롤백했거나 정리하지 못했을 때의 안내. 없으면 빈 문자열.
		/// </summary>
		public string TransactionWarning => SqlManager.GetTransactionWarning(RolledBackTransactionCount);

		public bool HasError => !string.IsNullOrEmpty(ErrorMessage);
		public bool HasTables => Tables.Any();
		public bool HasMessages => Messages.Any();
	}

	/// <summary>
	/// 프로시저/함수/뷰의 정의문과, 만들 때의 SET 설정(sys.sql_modules). 암호화된 개체는 Definition이 빈 문자열이다.
	/// </summary>
	public sealed record SqlModuleDefinition(string Definition, bool UsesAnsiNulls, bool UsesQuotedIdentifier);

	public sealed class TableSaveResult
	{
		public bool Success { get; private init; }
		public string Message { get; private init; } = string.Empty;
		public int Inserted { get; private init; }
		public int Updated { get; private init; }
		public int Deleted { get; private init; }
		public bool HasChanges => Inserted + Updated + Deleted > 0;

		public static TableSaveResult Ok(int inserted, int updated, int deleted) => new()
		{
			Success = true,
			Inserted = inserted,
			Updated = updated,
			Deleted = deleted,
			Message = $"I: {inserted}, U: {updated}, D: {deleted}"
		};

		public static TableSaveResult Fail(string message) => new() { Success = false, Message = message };
	}
}
