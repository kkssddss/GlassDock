using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using GlassDock.Core;
using GlassDock.Native;

namespace GlassDock.Shell;

/// <summary>
/// The first start's one question, before anything else is on the screen: which language. A plain Windows
/// dialog with a button each (the one Windows is in is picked by Enter); only when there is more than
/// English built in.
/// </summary>
public static unsafe class LanguagePrompt
{
    const int Chinese = 101, English = 102;

    /// <summary>"zh" or "en"; "auto" (as Windows) when it was closed without an answer; null when there is nothing to ask.</summary>
    public static string? Ask()
    {
        if (!Strings.HasChinese) return null;
        try
        {
            string[] names = Strings.LanguageNames;   // automatic, Chinese, English
            int size = GetSystemMetrics(11);          // a large icon's size here (SM_CXICON)
            nint icon = LoadImageW(Win32.GetModuleHandleW(null), 32512, 1, size, size, 0);   // the program's own (none shown without it)
            fixed (char* title = "GlassDock", head = Strings.PickLanguage, hint = Strings.PickLanguageHint, zh = names[1], en = names[2])
            {
                var buttons = stackalloc Button[2];
                buttons[0] = new Button { Id = Chinese, Text = zh };
                buttons[1] = new Button { Id = English, Text = en };
                var c = new Dialog
                {
                    Size = (uint)sizeof(Dialog),
                    Flags = 0x8 | 0x10 | 0x2,   // Esc closes it; the buttons as big command links; the icon is a handle
                    Icon = icon,
                    Title = title,
                    Head = head,
                    Text = hint,
                    ButtonCount = 2,
                    Buttons = buttons,
                    DefaultButton = Strings.WindowsChinese ? Chinese : English,
                    Callback = &OnEvent,
                };
                int hr = TaskDialogIndirect(&c, out int pressed, 0, 0);
                if (hr != 0) Log.Write($"language question: 0x{hr:X8}");
                string answer = pressed switch { Chinese => "zh", English => "en", _ => "auto" };
                Log.Write("language picked at the first start: " + answer);
                return answer;
            }
        }
        catch (Exception e)
        {
            Log.Write("language question: " + e.Message);
            return "auto";
        }
    }

    /// <summary>Once it is up: in front of everything (the program was just started, perhaps from a folder window over it).</summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    static int OnEvent(nint hwnd, uint what, nint w, nint l, nint data)
    {
        if (what == 0)   // created
        {
            Win32.SetWindowPos(hwnd, -1, 0, 0, 0, 0, 0x1 | 0x2);   // on top, its size and place as they are
            Win32.SetForegroundWindow(hwnd);
        }
        return 0;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct Button
    {
        public int Id;
        public char* Text;
    }

    /// <summary>TASKDIALOGCONFIG.</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct Dialog
    {
        public uint Size;
        public nint Parent, Instance;
        public uint Flags, CommonButtons;
        public char* Title;
        public nint Icon;
        public char* Head, Text;
        public uint ButtonCount;
        public Button* Buttons;
        public int DefaultButton;
        public uint RadioCount;
        public nint Radios;
        public int DefaultRadio;
        public nint Verification, More, MoreOpen, MoreClosed, FooterIcon, Footer;
        public delegate* unmanaged[Stdcall]<nint, uint, nint, nint, nint, int> Callback;
        public nint Data;
        public uint Width;
    }

    [DllImport("user32.dll")] static extern int GetSystemMetrics(int which);
    [DllImport("user32.dll")] static extern nint LoadImageW(nint module, nint name, uint type, int width, int height, uint flags);

    [DllImport("comctl32.dll")]
    static extern int TaskDialogIndirect(Dialog* config, out int pressed, nint radio, nint verification);
}
