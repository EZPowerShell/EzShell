using System.Globalization;
using Microsoft.Win32;
using EzShell.Tweaks;

namespace EzShell.Tests;

/// <summary>The saved Windows values, as far as they need no registry.</summary>
public static class TweaksTests
{
    [Test]
    public static void A_saved_number_below_zero_can_be_put_back_in_another_country()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            // Sweden writes the minus sign as U+2212. (With invariant globalization, on some Linux containers, as "-".)
            CultureInfo.CurrentCulture = new CultureInfo("sv-SE");
            var dword = ValueSnap.From("v", RegistryValueKind.DWord, -5); // what Windows hands out for 0xFFFFFFFB
            var qword = ValueSnap.From("v", RegistryValueKind.QWord, -5L);
            Check.Equal("-5", dword.Data, "DWord as saved");
            Check.Equal("-5", qword.Data, "QWord as saved");

            CultureInfo.CurrentCulture = new CultureInfo("en-US");
            Check.Equal(-5, (int)dword.ToData(), "DWord");
            Check.Equal(-5L, (long)qword.ToData(), "QWord");
            Check.Equal(-5, (int)new ValueSnap { Kind = "DWord", Data = "\u22125" }.ToData(), "saved by an older version in Sweden");
            Check.Equal(-5L, (long)new ValueSnap { Kind = "QWord", Data = "\u200E-5" }.ToData(), "saved by an older version in Israel");
            Check.Equal(7, (int)new ValueSnap { Kind = "DWord", Data = "7" }.ToData(), "an ordinary number");
            Check.Equal(0, (int)new ValueSnap { Kind = "DWord" }.ToData(), "no number");
        }
        finally { CultureInfo.CurrentCulture = before; }
    }
}
