using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace SqlServerWorkspace.Views.CustomControls
{
	/// <summary>
	/// ClearableTextBox.xaml에 대한 상호 작용 논리
	/// </summary>
	public partial class ClearableTextBox : UserControl
	{
		public ClearableTextBox()
		{
			InitializeComponent();
			TextBoxPart.TextChanged += TextBoxPart_TextChanged;
		}

		public static readonly DependencyProperty TextProperty =
			DependencyProperty.Register(nameof(Text), typeof(string), typeof(ClearableTextBox),
				new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnTextChanged));

		public string Text
		{
			get => (string)GetValue(TextProperty);
			set => SetValue(TextProperty, value);
		}

		public static readonly DependencyProperty PlaceholderProperty =
			DependencyProperty.Register(nameof(Placeholder), typeof(string), typeof(ClearableTextBox), new PropertyMetadata(string.Empty));

		/// <summary>
		/// 비어 있을 때 흐리게 보이는 안내 문구.
		/// </summary>
		public string Placeholder
		{
			get => (string)GetValue(PlaceholderProperty);
			set => SetValue(PlaceholderProperty, value);
		}

		private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
		{
			if (d is ClearableTextBox clearableTextBox && clearableTextBox.TextBoxPart != null)
			{
				clearableTextBox.TextBoxPart.Text = e.NewValue?.ToString();
			}
		}

		private void TextBoxPart_TextChanged(object sender, TextChangedEventArgs e)
		{
			var isEmpty = string.IsNullOrEmpty(TextBoxPart.Text);
			ClearButton.Visibility = isEmpty ? Visibility.Collapsed : Visibility.Visible;
			PlaceholderText.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;

			Text = TextBoxPart.Text;
		}

		private void ClearButton_MouseDown(object sender, MouseButtonEventArgs e)
		{
			TextBoxPart.Clear();
		}
	}
}
