# Compiles Planet.hlsl with the shader compiler that is part of Windows.
param([string]$Source, [string]$Out)
$ErrorActionPreference = 'Stop'
Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices;
public static class Hlsl {
  [DllImport("d3dcompiler_47.dll")] static extern int D3DCompile(byte[] src, IntPtr size, string name, IntPtr defs, IntPtr inc, string entry, string target, uint f1, uint f2, out IntPtr code, out IntPtr err);
  delegate IntPtr GetPtr(IntPtr self); delegate UIntPtr GetSize(IntPtr self);
  static byte[] Bytes(IntPtr blob) {
    IntPtr vt = Marshal.ReadIntPtr(blob);
    IntPtr p = ((GetPtr)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(vt, 3 * IntPtr.Size), typeof(GetPtr)))(blob);
    int n = (int)((GetSize)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(vt, 4 * IntPtr.Size), typeof(GetSize)))(blob);
    byte[] b = new byte[n]; Marshal.Copy(p, b, 0, n); Marshal.Release(blob); return b;
  }
  public static byte[] Compile(byte[] src) {
    IntPtr code, err; int hr = D3DCompile(src, (IntPtr)src.Length, "Planet.hlsl", IntPtr.Zero, IntPtr.Zero, "main", "ps_3_0", 0x8000, 0, out code, out err);
    if (hr < 0) throw new Exception(err == IntPtr.Zero ? "error " + hr : System.Text.Encoding.ASCII.GetString(Bytes(err)));
    return Bytes(code);
  }
}
'@
[IO.File]::WriteAllBytes($Out, [Hlsl]::Compile([IO.File]::ReadAllBytes($Source)))
