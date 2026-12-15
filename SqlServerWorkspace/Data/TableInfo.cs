namespace SqlServerWorkspace.Data
{
	public class TableInfo(string name, string catalog, string schema, List<TableColumnInfo> columns)
	{
		public string Name { get; set; } = name;
		public string Catalog { get; set; } = catalog;
		public string Schema { get; set; } = schema;
		public List<TableColumnInfo> Columns { get; set; } = columns;

		/// <summary>
		/// 테이블이 실제로 존재하는지(컬럼을 하나라도 읽었는지).
		/// </summary>
		public bool Exists => Columns.Count > 0;

		/// <summary>
		/// SQL에 넣을 수 있게 감싼 스키마 포함 이름.
		/// </summary>
		public SqlObjectName ObjectName => new(Schema, Name);

		public IEnumerable<TableColumnInfo> KeyColumns => Columns.Where(x => x.IsKey);

		/// <summary>
		/// 컬럼 이름은 서버 정렬 규칙과 무관하게 대소문자를 무시하고 찾는다.
		/// </summary>
		public TableColumnInfo? FindColumn(string columnName) => Columns.FirstOrDefault(c => c.Name.Equals(columnName, StringComparison.OrdinalIgnoreCase));

		public TableColumnInfo GetColumn(string columnName) => FindColumn(columnName) ?? throw new KeyNotFoundException($"'{Name}' 테이블에 '{columnName}' 컬럼이 없습니다.");
	}
}
