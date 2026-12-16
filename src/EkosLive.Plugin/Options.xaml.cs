using System.ComponentModel.Composition;
using System.Windows;

namespace EkosLive.Plugin;

/// <summary>Exported so NINA picks up the options page in Options.xaml.</summary>
[Export(typeof(ResourceDictionary))]
public partial class Options : ResourceDictionary
{
    public Options() => InitializeComponent();
}
