using System.Configuration;
using System.Data;
using System.Windows;

namespace RAY;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        SmoothScrollBehavior.Initialize();
        base.OnStartup(e);
    }
}

