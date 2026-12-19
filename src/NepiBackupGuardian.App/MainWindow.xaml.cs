using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using NepiBackupGuardian.App.ViewModels;

namespace NepiBackupGuardian.App;

public partial class MainWindow : Window
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaCaptionColor = 35;
    private const int DwmwaTextColor = 36;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public MainWindow()
    {
        InitializeComponent();
        Icon = CreateBrandIcon();
        SourceInitialized += (_, _) => ApplyLightTitleBar();
        var viewModel = new MainViewModel();
        DataContext = viewModel;
        Loaded += async (_, _) => await viewModel.HomeViewModel.RefreshAsync();
    }

    private void ApplyLightTitleBar()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero)
            {
                return;
            }

            // Force light native title bar so min/max/close buttons remain 100% native and match the light UI.
            var useDark = 0;
            _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref useDark, sizeof(int));

            // Match ColorBgCanvas (#F7FAFE) in COLORREF (0x00BBGGRR) and ColorTextPrimary (#0F1C2E).
            var captionColor = 0x00FEFAF7;
            _ = DwmSetWindowAttribute(hwnd, DwmwaCaptionColor, ref captionColor, sizeof(int));

            var textColor = 0x002E1C0F;
            _ = DwmSetWindowAttribute(hwnd, DwmwaTextColor, ref textColor, sizeof(int));
        }
        catch
        {
            // Older Windows builds ignore DWM caption colors safely; native title bar remains intact.
        }
    }

    private static ImageSource CreateBrandIcon()
    {
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(
            new SolidColorBrush(Color.FromRgb(0x18, 0x68, 0xDB)),
            null,
            new RectangleGeometry(new Rect(0, 0, 32, 32), 7, 7)));

        if (Application.Current?.TryFindResource("IconShield") is Geometry shield)
        {
            var shieldDrawing = new GeometryDrawing(Brushes.White, null, shield);
            var tg = new TransformGroup();
            tg.Children.Add(new ScaleTransform(0.85, 0.85));
            tg.Children.Add(new TranslateTransform(5.8, 5.2));
            group.Children.Add(new DrawingGroup { Transform = tg, Children = { shieldDrawing } });
        }

        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }
}
