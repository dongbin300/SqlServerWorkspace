using System.Data;
using System.Globalization;
using System.Text;

namespace SqlServerWorkspace.Data
{
	public class WhereCondition
	{
		public string LogicalOperator { get; set; } = string.Empty;
		public string Column { get; set; } = string.Empty;
		public string Operator { get; set; } = string.Empty;
		public string Value { get; set; } = string.Empty;
	}

	public class OrderCondition
	{
		public string Column { get; set; } = string.Empty;
		public string Direction { get; set; } = string.Empty;
	}

	/// <summary>
	/// 테이블 뷰의 조회 쿼리를 만든다(Where/Order 패널).
	/// </summary>
	public static class TableQueryBuilder
	{
		/// <summary>
		/// 테이블 탭을 처음 열 때 읽는 행 수. 예전에는 SELECT *로 전부 읽어 큰 테이블을 한 번 누르면 앱이 멈췄다.
		/// 편집기에서 TOP을 지우고 Run하면 전부 읽을 수 있다.
		/// </summary>
		public const int DefaultRowLimit = 1000;

		public static string BuildDefaultQuery(SqlObjectName table)
		{
			return $"SELECT TOP ({DefaultRowLimit}) * FROM {table.Quoted}";
		}

		public static string Build(SqlObjectName table, IReadOnlyList<WhereCondition> whereConditions, IReadOnlyList<OrderCondition> orderConditions, TableInfo? tableInfo)
		{
			var builder = new StringBuilder($"SELECT * FROM {table.Quoted}" + Environment.NewLine);

			for (int i = 0; i < whereConditions.Count; i++)
			{
				var condition = whereConditions[i];
				// 첫 조건은 항상 WHERE. 앞 패널을 지운 뒤 남은 조건이 AND/OR로 시작해 구문 오류가 나지 않게 한다.
				var logicalOperator = i == 0 ? "WHERE" : (condition.LogicalOperator is "OR" ? "OR" : "AND");
				builder.AppendLine($"{logicalOperator} {BuildCondition(condition, tableInfo?.FindColumn(condition.Column))}");
			}

			if (orderConditions.Count > 0)
			{
				builder.AppendLine("ORDER BY");
				builder.Append(string.Join(", ", orderConditions.Select(x => $"{SqlObjectName.Quote(x.Column)} {(x.Direction.Equals("DESC", StringComparison.OrdinalIgnoreCase) ? "DESC" : "ASC")}")));
			}

			return builder.ToString();
		}

		/// <summary>
		/// 조건 하나. 값이 NULL이면 IS [NOT] NULL로 바꾼다(= NULL은 항상 거짓이라 아무 행도 안 나왔다).
		/// 문자열의 작은따옴표는 두 번 써서 이스케이프한다(예전에는 O'Brien 같은 값에서 구문 오류가 났다).
		/// </summary>
		public static string BuildCondition(WhereCondition condition, TableColumnInfo? column)
		{
			var columnName = SqlObjectName.Quote(condition.Column);
			var isNotEqual = condition.Operator is "<>" or "!=";
			var value = condition.Value ?? string.Empty;

			if (value.Trim().Equals("NULL", StringComparison.OrdinalIgnoreCase))
			{
				return $"{columnName} {(isNotEqual ? "IS NOT NULL" : "IS NULL")}";
			}

			var op = isNotEqual ? "<>" : "=";

			// 이미 따옴표로 감싸 입력했으면 그대로 쓴다(빈 문자열 ''도 여기에 해당).
			if (value.Length >= 2 && value.StartsWith('\'') && value.EndsWith('\''))
			{
				return $"{columnName} {op} {value}";
			}

			if (column != null && IsNumeric(column.TrueType) && decimal.TryParse(value.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out _))
			{
				return $"{columnName} {op} {value.Trim()}";
			}

			var prefix = column != null && IsUnicode(column.TrueType) ? "N" : string.Empty;
			return $"{columnName} {op} {prefix}'{value.Replace("'", "''")}'";
		}

		private static bool IsNumeric(SqlDbType type) => type is SqlDbType.BigInt
			or SqlDbType.Int
			or SqlDbType.SmallInt
			or SqlDbType.TinyInt
			or SqlDbType.Decimal
			or SqlDbType.Float
			or SqlDbType.Real
			or SqlDbType.Money
			or SqlDbType.SmallMoney
			or SqlDbType.Bit;

		private static bool IsUnicode(SqlDbType type) => type is SqlDbType.NChar or SqlDbType.NVarChar or SqlDbType.NText;
	}
}
