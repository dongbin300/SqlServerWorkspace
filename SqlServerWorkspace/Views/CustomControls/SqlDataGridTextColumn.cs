using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace SqlServerWorkspace.Views.CustomControls
{
	/// <summary>
	/// 결과/테이블 그리드의 글자 컬럼. 보기용 글자에서만 NULL을 흐린 기울임꼴 "NULL"로, 바이너리를 0x… 로 보여 준다.
	/// 편집할 때는 원래 바인딩(빈 칸 = NULL)을 그대로 쓴다.
	/// 예전에는 NULL과 빈 문자열이 똑같이 빈 칸으로 보여 구분할 수 없었고, 바이너리는 "System.Byte[]"로 보였다.
	/// 컬럼 가상화로 스크롤할 때마다 셀이 새로 만들어지므로 셀 하나를 만드는 비용을 줄인다(바인딩 설명은 컬럼마다 한 번만 만든다).
	/// </summary>
	public class SqlDataGridTextColumn : DataGridTextColumn
	{
		private Binding? displayBinding;
		private Binding? isNullBinding;

		protected override void OnBindingChanged(BindingBase oldBinding, BindingBase newBinding)
		{
			base.OnBindingChanged(oldBinding, newBinding);
			displayBinding = null;
			isNullBinding = null;
		}

		protected override FrameworkElement GenerateElement(DataGridCell cell, object dataItem)
		{
			if (Binding is not Binding binding)
			{
				return base.GenerateElement(cell, dataItem);
			}

			displayBinding ??= new Binding
			{
				Path = binding.Path,
				Mode = BindingMode.OneWay,
				StringFormat = binding.StringFormat,
				ConverterCulture = binding.ConverterCulture,
				Converter = CellDisplayConverter.Instance
			};

			// 스타일(GridCellText)이 Tag가 true면 흐린 기울임꼴로 그린다.
			isNullBinding ??= new Binding
			{
				Path = binding.Path,
				Mode = BindingMode.OneWay,
				Converter = IsNullConverter.Instance
			};

			var textBlock = new TextBlock { Style = ElementStyle };
			BindingOperations.SetBinding(textBlock, TextBlock.TextProperty, displayBinding);
			BindingOperations.SetBinding(textBlock, FrameworkElement.TagProperty, isNullBinding);
			return textBlock;
		}
	}

	/// <summary>
	/// 셀에 보일 값. NULL → "NULL", 바이너리 → 0x16진수(앞 64바이트까지).
	/// </summary>
	public sealed class CellDisplayConverter : IValueConverter
	{
		public static readonly CellDisplayConverter Instance = new();

		private const int MaxBinaryLength = 64;

		public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
		{
			return value switch
			{
				null or DBNull => "NULL",
				byte[] bytes => bytes.Length > MaxBinaryLength
					? $"0x{System.Convert.ToHexString(bytes, 0, MaxBinaryLength)}…"
					: $"0x{System.Convert.ToHexString(bytes)}",
				_ => value
			};
		}

		public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
	}

	public sealed class IsNullConverter : IValueConverter
	{
		public static readonly IsNullConverter Instance = new();

		private static readonly object True = true;
		private static readonly object False = false;

		public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is null or DBNull ? True : False;

		public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
	}
}
