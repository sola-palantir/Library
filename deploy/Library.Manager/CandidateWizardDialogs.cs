using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Library.Manager;

// Local OS dialogs only. Nothing is registered as a protocol handler, HTTP
// bridge, shell command provider, or browser path picker.
[SupportedOSPlatform("windows")]
internal static class CandidateWizardDialogs
{
    const string Title="Library · Candidate Workspace";
    internal static bool Confirm(string message,string title=Title)=>MessageBoxW(IntPtr.Zero,message,title,0x00000124)==6; // Yes/No, default No
    internal static void Info(string message,string title=Title)=>_=MessageBoxW(IntPtr.Zero,message,title,0x40);
    internal static void Error(string message,string title=Title)=>_=MessageBoxW(IntPtr.Zero,message,title,0x10);
    internal static string? Selection(string title="Choose exported, reviewed Library candidate selection")
    {
        const int capacity=32768;
        IntPtr file=Marshal.AllocHGlobal(capacity*2);
        // Marshal the double-NUL filter explicitly, not as a single string.
        IntPtr filter=Marshal.StringToHGlobalUni("Library selection JSON\0*.json\0\0");
        try
        {
            Marshal.WriteInt16(file,0);
            var request=new OpenFile{Size=Marshal.SizeOf<OpenFile>(),Filter=filter,
                File=file,MaxFile=capacity,Title=title,
                Flags=0x80000|0x1000|0x800|0x8,DefaultExtension="json"};
            if(GetOpenFileNameW(request))return Marshal.PtrToStringUni(file);
            if(CommDlgExtendedError()!=0)throw new IOException("The local selection dialog refused.");
            return null;
        }
        finally{Marshal.FreeHGlobal(filter);Marshal.FreeHGlobal(file);}
    }
    internal static string? Folder(string title)
    {
        IntPtr display=Marshal.AllocHGlobal(260*2),item=IntPtr.Zero;
        try
        {
            var info=new Browse{DisplayName=display,Title=title,Flags=0x1|0x40|0x200};
            item=SHBrowseForFolderW(ref info);
            if(item==IntPtr.Zero)return null;
            var path=new StringBuilder(260);
            if(!SHGetPathFromIDListW(item,path))throw new IOException("Choose an ordinary local filesystem directory.");
            return path.ToString();
        }
        finally{if(item!=IntPtr.Zero)Marshal.FreeCoTaskMem(item);Marshal.FreeHGlobal(display);}
    }
    internal sealed class Progress:ICandidateWizardProgress
    {
        readonly IProgressDialog dialog;bool disposed;
        internal Progress(string operation,string details,string title=Title)
        {
            var type=Type.GetTypeFromCLSID(new Guid("F8383852-FCD3-11D1-A6B9-006097DF5BD4"),true)!;
            dialog=(IProgressDialog)(Activator.CreateInstance(type)??throw new IOException("Local progress dialog unavailable."));
            try
            {
                Check(dialog.SetTitle(title));Check(dialog.SetLine(1,operation,false,IntPtr.Zero));
                Check(dialog.SetLine(2,details,false,IntPtr.Zero));
                Check(dialog.SetCancelMsg("Stopping. Incomplete evidence is retained for review.",IntPtr.Zero));
                // Marquee, no fabricated percentage or ETA. This is a
                // process-liveness indicator; the actual encoding telemetry
                // lives in the dedicated authenticated workspace.
                Check(dialog.StartProgressDialog(IntPtr.Zero,IntPtr.Zero,0x20|0x8|0x4,IntPtr.Zero));
            }
            catch{Marshal.ReleaseComObject(dialog);throw;}
        }
        static void Check(int hr){if(hr<0)Marshal.ThrowExceptionForHR(hr);}
        public bool Cancelled=>dialog.HasUserCancelled();
        public void Line(string text)=>Check(dialog.SetLine(2,text,false,IntPtr.Zero));
        public void Dispose()
        {
            if(disposed)return;disposed=true;
            try{_=dialog.StopProgressDialog();}finally{Marshal.ReleaseComObject(dialog);}
        }
    }
    [ComImport,Guid("EBBC7C04-315E-11D2-B62F-006097DF5BD4"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IProgressDialog
    {
        [PreserveSig]int StartProgressDialog(IntPtr parent,IntPtr enableModeless,uint flags,IntPtr reserved);
        [PreserveSig]int StopProgressDialog();
        [PreserveSig]int SetTitle([MarshalAs(UnmanagedType.LPWStr)]string title);
        [PreserveSig]int SetAnimation(IntPtr instance,uint resource);
        [PreserveSig] [return:MarshalAs(UnmanagedType.Bool)]bool HasUserCancelled();
        [PreserveSig]int SetProgress(uint complete,uint total);
        [PreserveSig]int SetProgress64(ulong complete,ulong total);
        [PreserveSig]int SetLine(uint line,[MarshalAs(UnmanagedType.LPWStr)]string text,[MarshalAs(UnmanagedType.Bool)]bool compact,IntPtr reserved);
        [PreserveSig]int SetCancelMsg([MarshalAs(UnmanagedType.LPWStr)]string text,IntPtr reserved);
        [PreserveSig]int Timer(uint action,IntPtr reserved);
    }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    sealed class OpenFile
    {
        public int Size;public IntPtr Owner,Instance,Filter,CustomFilter;
        public int MaxCustomFilter,FilterIndex;public IntPtr File;public int MaxFile;public IntPtr FileTitle;
        public int MaxFileTitle;public string? InitialDirectory,Title;public int Flags;public short FileOffset,FileExtension;
        public string? DefaultExtension;public IntPtr CustomData,Hook,Template,Reserved;public int Reserved2,FlagsEx;
    }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct Browse
    {
        public IntPtr Owner,Root;public IntPtr DisplayName;public string Title;
        public uint Flags;public IntPtr Callback,Parameter;public int Image;
    }
    [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]static extern int MessageBoxW(IntPtr window,string text,string caption,uint type);
    [DllImport("comdlg32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)] [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool GetOpenFileNameW([In,Out]OpenFile request);
    [DllImport("comdlg32.dll",ExactSpelling=true)]static extern uint CommDlgExtendedError();
    [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]static extern IntPtr SHBrowseForFolderW(ref Browse browse);
    [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)] [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool SHGetPathFromIDListW(IntPtr item,StringBuilder path);
}
