using System.IO;
using System.Reflection.PortableExecutable;
using AeroExplorer.Services;

namespace AeroExplorer.Tests;

public class ShellMenuTests
{
    /// <summary>
    /// With hardware shadow stacks on, Windows ends the app when a menu add-on made with the old
    /// .NET Framework (such as Locale Emulator's) handles an error of its own.
    /// </summary>
    [Fact]
    public void App_IsBuiltWithoutShadowStacks()
    {
        const int extendedCharacteristics = 20, cetCompatible = 1;
        string exe = Path.ChangeExtension(typeof(ShellMenuSession).Assembly.Location, ".exe");
        using var reader = new PEReader(File.OpenRead(exe));
        foreach (var entry in reader.ReadDebugDirectory().Where(e => (int)e.Type == extendedCharacteristics))
        {
            int flags = reader.GetSectionData(entry.DataRelativeVirtualAddress).GetReader().ReadInt32();
            Assert.Equal(0, flags & cetCompatible);
        }
    }
}
