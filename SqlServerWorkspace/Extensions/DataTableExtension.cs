using SqlServerWorkspace.Data;
using SqlServerWorkspace.Views.CustomControls;

using System.Data;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace SqlServerWorkspace.Extensions
{
	public static class DataTableExtension
	{
		/// <summary>
		/// 날짜 표시/편집 형식. 소수 초는 있는 만큼만(최대 7자리, 0이면 생략) 보여 준다.
		/// 예전에는 초까지만 보여 줘서, 셀을 편집하면(다른 부분만 고쳐도) 밀리초가 0으로 바뀌어 저장됐다.
		/// </summary>
		public const string DateTimeFormat = "yyyy-MM-dd HH:mm:ss.FFFFFFF";

		public const string DateTimeOffsetFormat = "yyyy-MM-dd HH:mm:ss.FFFFFFF zzz";

		/// <summary>
		/// 날짜 컬럼이면 형식을 붙인다. 바인딩의 문화권은 고정해서 PC 설정과 관계없이 같은 형식으로 읽고 쓴다.
		/// </summary>
		private static void ApplyDateFormat(Binding binding, Type dataType)
		{
			if (dataType == typeof(DateTime))
			{
				binding.StringFormat = DateTimeFormat;
			}
			else if (dataType == typeof(DateTimeOffset))
			{
				binding.StringFormat = DateTimeOffsetFormat;
			}
			else
			{
				return;
			}

			binding.ConverterCulture = CultureInfo.InvariantCulture;
		}

		/// <summary>
		/// 긴 글자(nvarchar(max) 등) 하나 때문에 컬럼이 화면 밖까지 넓어지지 않게 한다. 넘치는 글자는 …로 줄인다.
		/// </summary>
		private const double MaxColumnWidth = 480;

		/// <summary>
		/// 셀 글자 스타일. 숫자는 오른쪽, 나머지는 왼쪽 정렬(예전에는 모두 가운데 정렬이라 자릿수 비교가 어려웠다).
		/// 명시 스타일을 주면 앱 전체의 암시적 TextBlock 스타일(고정 높이, 가운데 정렬)도 셀마다 적용되지 않는다.
		/// </summary>
		private static Style GetCellStyle(Type dataType)
		{
			var isNumber = dataType == typeof(int) || dataType == typeof(long) || dataType == typeof(short) || dataType == typeof(byte)
				|| dataType == typeof(decimal) || dataType == typeof(double) || dataType == typeof(float);
			return (Style)Application.Current.Resources[isNumber ? "GridCellNumber" : "GridCellText"];
		}

		public static IEnumerable<string> Field(this DataTable dataTable, string fieldName)
		{
			return dataTable.Rows.Cast<DataRow>().Where(row => row[fieldName] != DBNull.Value).Select(row => row[fieldName].ToString() ?? string.Empty);
		}

		/// <summary>
		/// [이름] 형태의 바인딩 경로로 안전하게 묶을 수 있는 컬럼 이름인지.
		/// WPF 속성 경로 문법은 '.', ',', ']', '(' 같은 문자를 특별하게 해석해서, 그런 이름은
		/// 그리드를 만들 때 예외가 나거나(결과 전체가 안 보임) 새 행을 확정할 때 예외가 났다.
		/// </summary>
		internal static bool IsSimpleBindingName(string name)
		{
			return name.Length > 0 && name.All(c => char.IsLetterOrDigit(c) || c is '_' or ' ' or '#' or '@' or '$' or '-');
		}

		/// <summary>
		/// 컬럼 바인딩. 이름이 특이하면 이름 대신 순서(DataRowView[int])로 읽기 전용 바인딩을 만든다.
		/// </summary>
		internal static Binding CreateColumnBinding(DataColumn column, out bool isReadOnlyBinding)
		{
			if (IsSimpleBindingName(column.ColumnName))
			{
				isReadOnlyBinding = false;
				return new Binding($"[{column.ColumnName}]");
			}

			isReadOnlyBinding = true;
			return new Binding { Path = new PropertyPath("[(0)]", column.Ordinal), Mode = BindingMode.OneWay };
		}

		/// <summary>
		/// 편집용 그리드 컬럼을 만든다. 머리글은 [이름, 형식, 키 표시(*), 설명] 배열이다(App.xaml의 DarkDataGrid 머리글 템플릿).
		/// 테이블에 없는 컬럼(조인, 별칭, 계산식)은 형식을 결과에서 가져와 읽기 전용으로 둔다.
		/// 예전에는 tableInfo.Columns.First(...)가 예외를 던져 그런 쿼리는 결과가 아예 표시되지 않았다.
		/// Identity/계산 컬럼/rowversion/UDT도 저장되지 않으므로 읽기 전용으로 둔다.
		/// </summary>
		public static void FillSqlDataTable(this DataGrid dataGrid, DataTable dataTable, TableInfo? tableInfo)
		{
			foreach (DataColumn column in dataTable.Columns)
			{
				var binding = CreateColumnBinding(column, out var isReadOnlyBinding);

				ApplyDateFormat(binding, column.DataType);

				// 앱이 지은 이름(Column2, id_2)은 실제 컬럼 이름과 같아도 그 컬럼이 아니다.
				var tableColumn = SqlManager.IsGeneratedColumnName(column) ? null : tableInfo?.FindColumn(column.ColumnName);

				string displayType;
				bool isReadOnly;
				if (tableColumn != null)
				{
					// Auto Increment(Identity) 타입은 뒤에 + 붙힘
					displayType = tableColumn.ToTypeString();
					if (tableColumn.IsIdentity)
					{
						displayType += "+";
					}
					isReadOnly = !tableColumn.IsWritable;
				}
				else
				{
					displayType = column.DataType.Name;
					isReadOnly = true;
				}

				var dataGridColumn = new SqlDataGridTextColumn
				{
					Header = new string[]
					{
						column.ColumnName,								// Column Name
						displayType,									// Column DataType
						tableColumn?.IsKey == true ? "*" : "",			// Column Key Flag
						tableColumn?.Description ?? string.Empty,		// Column Description
					},
					Binding = binding,
					IsReadOnly = isReadOnly || isReadOnlyBinding,
					SortMemberPath = column.ColumnName,
					// WPF가 정렬 문자열을 만들 때 ]를 이스케이프하지 않아 예외가 난다.
					CanUserSort = !column.ColumnName.Contains(']'),
					ElementStyle = GetCellStyle(column.DataType),
					EditingElementStyle = (Style)Application.Current.Resources["DataGridCellTextBox"],
					MaxWidth = MaxColumnWidth
				};

				dataGrid.Columns.Add(dataGridColumn);
			}
		}

		public static void FillSqlDataTableSimple(this DataGrid dataGrid, DataTable dataTable)
		{
			foreach (DataColumn column in dataTable.Columns)
			{
				var binding = CreateColumnBinding(column, out _);

				ApplyDateFormat(binding, column.DataType);

				var dataGridColumn = new SqlDataGridTextColumn
				{
					// 머리글의 _는 단축키 표시로 먹히므로 두 번 쓴다.
					Header = column.ColumnName.Replace("_", "__"),
					Binding = binding,
					SortMemberPath = column.ColumnName,
					CanUserSort = !column.ColumnName.Contains(']'),
					ElementStyle = GetCellStyle(column.DataType),
					MaxWidth = MaxColumnWidth
				};

				dataGrid.Columns.Add(dataGridColumn);
			}
		}
	}
}
