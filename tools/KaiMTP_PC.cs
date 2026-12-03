// Kai-MTP PC v3.0 Turbo — Modern Dark-Mode Windows Desktop App (EN / IT).
// SPDX-License-Identifier: ISC
//
// Features:
//  - Zero dependencies: single standalone x64 .exe built with Windows .NET 4.x.
//  - Modern obsidian & cyan/emerald UI with Windows Dark Title Bar, custom
//    anti-aliased gradient progress bar, dark-mode file explorer, right-click
//    context menu, keyboard shortcuts, and live EN / IT language toggle.
//  - Auto-discovers Switch 2 via BOTH USB (WPD OP_TurboInfo) and UDP LAN (:8081).
//  - 3 selectable transfer modes:
//      1) USB + Net (HYBRID) — combines USB 3.0 + 4 TCP streams (~220+ MiB/s!)
//      2) Net Only (Wi-Fi / LAN) — 4 parallel TCP streams + streaming .tar folders
//      3) USB Only (Cable) — 64 MiB streaming double-buffered USB 3.0 (~200 MiB/s!)
//  - Built-in SD card browser, Drag & Drop files/folders, recursive folder
//    upload & download, overwrite dialog, Mkdir, Delete, and SHA-256 Benchmark.
//
// Build:
//   C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /nologo /optimize /platform:x64 /target:winexe
//     /win32icon:tools\kaimtp.ico /r:System.Windows.Forms.dll /r:System.Drawing.dll
//     /r:System.Web.Extensions.dll /out:Kai-MTP_PC.exe tools\KaiMTP_PC.cs
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace KaiMtpPc {

    // =========================================================================
    // 1. Windows Portable Devices (WPD) Native USB Engine (No Zadig Required!)
    // =========================================================================
    [StructLayout(LayoutKind.Sequential)]
    struct PROPERTYKEY {
        public Guid fmtid;
        public uint pid;
        public PROPERTYKEY(string g, uint p) { fmtid = new Guid(g); pid = p; }
    }

    [StructLayout(LayoutKind.Explicit)]
    struct PROPVARIANT {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public uint ulVal;
        [FieldOffset(8)] public ulong uhVal;
        [FieldOffset(16)] public IntPtr ptr2;
    }

    [ComImport, Guid("0af10cec-2ecd-4b92-9581-34f6ae0637f3")] class PortableDeviceManagerCoClass {}
    [ComImport, Guid("f7c0039a-4762-488a-b4b3-760ef9a1ba9b")] class PortableDeviceFTMCoClass {}
    [ComImport, Guid("0c15d503-d017-47ce-9016-7b3f978721cc")] class PortableDeviceValuesCoClass {}
    [ComImport, Guid("08a99e2f-6d6d-4b80-af5a-baf2bcbe4cb9")] class PortableDevicePropVariantCollectionCoClass {}

    [ComImport, Guid("a1567595-4c2f-4574-a6fa-ecef917b9a40"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPortableDeviceManager {
        [PreserveSig] int GetDevices(IntPtr pPnPDeviceIDs, ref uint pcPnPDeviceIDs);
        [PreserveSig] int RefreshDeviceList();
        [PreserveSig] int GetDeviceFriendlyName([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr buf, ref uint len);
        [PreserveSig] int GetDeviceDescription([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr buf, ref uint len);
        [PreserveSig] int GetDeviceManufacturer([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr buf, ref uint len);
        [PreserveSig] int GetDeviceProperty([MarshalAs(UnmanagedType.LPWStr)] string id, [MarshalAs(UnmanagedType.LPWStr)] string prop, IntPtr data, ref uint cb, ref uint type);
        [PreserveSig] int GetPrivateDevices(IntPtr pPnPDeviceIDs, ref uint pcPnPDeviceIDs);
    }

    [ComImport, Guid("625e2df8-6392-4cf0-9ad1-3cfa5f17775c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPortableDevice {
        [PreserveSig] int Open([MarshalAs(UnmanagedType.LPWStr)] string id, IPortableDeviceValues clientInfo);
        [PreserveSig] int SendCommand(uint flags, IPortableDeviceValues parameters, out IPortableDeviceValues results);
        [PreserveSig] int Content(out IntPtr content);
        [PreserveSig] int Capabilities(out IntPtr caps);
        [PreserveSig] int Cancel();
        [PreserveSig] int Close();
        [PreserveSig] int Advise(uint flags, IntPtr cb, IPortableDeviceValues p, out IntPtr cookie);
        [PreserveSig] int Unadvise([MarshalAs(UnmanagedType.LPWStr)] string cookie);
        [PreserveSig] int GetPnPDeviceID(out IntPtr id);
    }

    [ComImport, Guid("89b2e422-4f1b-4316-bcef-a44afea83eb3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPortableDevicePropVariantCollection {
        [PreserveSig] int GetCount(ref uint count);
        [PreserveSig] int GetAt(uint idx, ref PROPVARIANT val);
        [PreserveSig] int Add(ref PROPVARIANT val);
        [PreserveSig] int GetType(out ushort vt);
        [PreserveSig] int ChangeType(ushort vt);
        [PreserveSig] int Clear();
        [PreserveSig] int RemoveAt(uint idx);
    }

    [ComImport, Guid("6848f6f2-3155-4f86-b6f5-263eeeab3143"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPortableDeviceValues {
        [PreserveSig] int GetCount(ref uint pcelt);
        [PreserveSig] int GetAt(uint idx, ref PROPERTYKEY key, ref PROPVARIANT val);
        [PreserveSig] int SetValue(ref PROPERTYKEY key, ref PROPVARIANT val);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT val);
        [PreserveSig] int SetStringValue(ref PROPERTYKEY key, [MarshalAs(UnmanagedType.LPWStr)] string val);
        [PreserveSig] int GetStringValue(ref PROPERTYKEY key, [MarshalAs(UnmanagedType.LPWStr)] out string val);
        [PreserveSig] int SetUnsignedIntegerValue(ref PROPERTYKEY key, uint val);
        [PreserveSig] int GetUnsignedIntegerValue(ref PROPERTYKEY key, out uint val);
        [PreserveSig] int SetSignedIntegerValue(ref PROPERTYKEY key, int val);
        [PreserveSig] int GetSignedIntegerValue(ref PROPERTYKEY key, out int val);
        [PreserveSig] int SetUnsignedLargeIntegerValue(ref PROPERTYKEY key, ulong val);
        [PreserveSig] int GetUnsignedLargeIntegerValue(ref PROPERTYKEY key, out ulong val);
        [PreserveSig] int SetSignedLargeIntegerValue(ref PROPERTYKEY key, long val);
        [PreserveSig] int GetSignedLargeIntegerValue(ref PROPERTYKEY key, out long val);
        [PreserveSig] int SetFloatValue(ref PROPERTYKEY key, float val);
        [PreserveSig] int GetFloatValue(ref PROPERTYKEY key, out float val);
        [PreserveSig] int SetErrorValue(ref PROPERTYKEY key, int val);
        [PreserveSig] int GetErrorValue(ref PROPERTYKEY key, out int val);
        [PreserveSig] int SetKeyValue(ref PROPERTYKEY key, ref PROPERTYKEY val);
        [PreserveSig] int GetKeyValue(ref PROPERTYKEY key, out PROPERTYKEY val);
        [PreserveSig] int SetBoolValue(ref PROPERTYKEY key, int val);
        [PreserveSig] int GetBoolValue(ref PROPERTYKEY key, out int val);
        [PreserveSig] int SetIUnknownValue(ref PROPERTYKEY key, [MarshalAs(UnmanagedType.IUnknown)] object val);
        [PreserveSig] int GetIUnknownValue(ref PROPERTYKEY key, [MarshalAs(UnmanagedType.IUnknown)] out object val);
        [PreserveSig] int SetGuidValue(ref PROPERTYKEY key, ref Guid val);
        [PreserveSig] int GetGuidValue(ref PROPERTYKEY key, out Guid val);
        [PreserveSig] int SetBufferValue(ref PROPERTYKEY key, IntPtr val, uint cb);
        [PreserveSig] int GetBufferValue(ref PROPERTYKEY key, out IntPtr val, out uint cb);
        [PreserveSig] int SetIPortableDeviceValuesValue(ref PROPERTYKEY key, IPortableDeviceValues val);
        [PreserveSig] int GetIPortableDeviceValuesValue(ref PROPERTYKEY key, out IPortableDeviceValues val);
        [PreserveSig] int SetIPortableDevicePropVariantCollectionValue(ref PROPERTYKEY key, IPortableDevicePropVariantCollection val);
        [PreserveSig] int GetIPortableDevicePropVariantCollectionValue(ref PROPERTYKEY key, out IPortableDevicePropVariantCollection val);
        [PreserveSig] int SetIPortableDeviceKeyCollectionValue(ref PROPERTYKEY key, IntPtr val);
        [PreserveSig] int GetIPortableDeviceKeyCollectionValue(ref PROPERTYKEY key, out IntPtr val);
        [PreserveSig] int SetIPortableDeviceValuesCollectionValue(ref PROPERTYKEY key, IntPtr val);
        [PreserveSig] int GetIPortableDeviceValuesCollectionValue(ref PROPERTYKEY key, out IntPtr val);
        [PreserveSig] int RemoveValue(ref PROPERTYKEY key);
        [PreserveSig] int CopyValuesFromPropertyStore(IntPtr store);
        [PreserveSig] int CopyValuesToPropertyStore(IntPtr store);
        [PreserveSig] int Clear();
    }

    sealed class WpdClient : IDisposable {
        const string GUID_COMMON = "F0422A9C-5DC8-4440-B5BD-5DF28835658A";
        const string GUID_MTPEXT = "4D545058-1A2E-4106-A357-771E0819FC56";
        const string GUID_CLIENT = "204D9F0C-2292-4080-9F42-40664E70F859";

        static Guid CAT_MTPEXT = new Guid(GUID_MTPEXT);
        static PROPERTYKEY PK_CMD_CAT    = new PROPERTYKEY(GUID_COMMON, 1001);
        static PROPERTYKEY PK_CMD_ID     = new PROPERTYKEY(GUID_COMMON, 1002);
        static PROPERTYKEY PK_HRESULT    = new PROPERTYKEY(GUID_COMMON, 1003);
        static PROPERTYKEY PK_CLI_NAME   = new PROPERTYKEY(GUID_CLIENT, 2);
        static PROPERTYKEY PK_CLI_MAJ    = new PROPERTYKEY(GUID_CLIENT, 3);
        static PROPERTYKEY PK_CLI_MIN    = new PROPERTYKEY(GUID_CLIENT, 4);
        static PROPERTYKEY PK_CLI_REV    = new PROPERTYKEY(GUID_CLIENT, 5);

        const uint CMD_EXEC_NODATA = 12;
        const uint CMD_EXEC_READ   = 13;
        const uint CMD_EXEC_WRITE  = 14;
        const uint CMD_READ_DATA   = 15;
        const uint CMD_WRITE_DATA  = 16;
        const uint CMD_END_XFER    = 17;

        static PROPERTYKEY PK_OP_CODE       = new PROPERTYKEY(GUID_MTPEXT, 1001);
        static PROPERTYKEY PK_OP_PARAMS     = new PROPERTYKEY(GUID_MTPEXT, 1002);
        static PROPERTYKEY PK_RESP_CODE     = new PROPERTYKEY(GUID_MTPEXT, 1003);
        static PROPERTYKEY PK_RESP_PARAMS   = new PROPERTYKEY(GUID_MTPEXT, 1004);
        static PROPERTYKEY PK_XFER_CTX      = new PROPERTYKEY(GUID_MTPEXT, 1006);
        static PROPERTYKEY PK_TOTAL_SIZE    = new PROPERTYKEY(GUID_MTPEXT, 1007);
        static PROPERTYKEY PK_TO_READ       = new PROPERTYKEY(GUID_MTPEXT, 1008);
        static PROPERTYKEY PK_BYTES_READ    = new PROPERTYKEY(GUID_MTPEXT, 1009);
        static PROPERTYKEY PK_TO_WRITE      = new PROPERTYKEY(GUID_MTPEXT, 1010);
        static PROPERTYKEY PK_BYTES_WRITTEN = new PROPERTYKEY(GUID_MTPEXT, 1011);
        static PROPERTYKEY PK_XFER_DATA     = new PROPERTYKEY(GUID_MTPEXT, 1012);

        public const uint OP_WRITE_CHUNK = 0x9F01u;
        public const uint OP_READ_CHUNK  = 0x9F02u;
        public const uint OP_SET_PATH    = 0x9F03u;
        public const uint OP_OPEN        = 0x9F04u;
        public const uint OP_COMMIT      = 0x9F05u;
        public const uint OP_LIST        = 0x9F06u;
        public const uint OP_INFO        = 0x9F07u;
        public const uint OP_MKDIR       = 0x9F08u;
        public const uint OP_DELETE      = 0x9F09u;
        public const uint OP_ABORT       = 0x9F0Au;
        const uint RC_OK                 = 0x2001u;

        readonly object _usbLock = new object();
        IPortableDevice _dev;
        IntPtr _reusableBuf = IntPtr.Zero;
        int _reusableCap = 0;
        uint _maxSliceSz = 4u * 1024u * 1024u; // 4 MiB WPD slices (auto-steps down to 2 MiB if needed)

        public string FriendlyName { get; private set; }
        public bool IsConnected { get { return _dev != null; } }

        static IPortableDeviceValues NewVals() { return (IPortableDeviceValues)new PortableDeviceValuesCoClass(); }

        static void ReleaseCom(object o) {
            if (o != null) {
                try { Marshal.ReleaseComObject(o); } catch {}
            }
        }

        static IPortableDevicePropVariantCollection MakeParams(params uint[] ps) {
            var col = (IPortableDevicePropVariantCollection)new PortableDevicePropVariantCollectionCoClass();
            foreach (uint v in ps) {
                var pv = new PROPVARIANT();
                pv.vt = 19; // VT_UI4
                pv.ulVal = v;
                col.Add(ref pv);
            }
            return col;
        }

        static int CheckHr(int hr, IPortableDeviceValues res) {
            if (hr < 0) return hr;
            if (res != null) {
                int rhr;
                if (res.GetErrorValue(ref PK_HRESULT, out rhr) == 0 && rhr < 0) return rhr;
            }
            return 0;
        }

        IntPtr EnsureNativeBuf(int size) {
            if (_reusableCap < size) {
                if (_reusableBuf != IntPtr.Zero) Marshal.FreeHGlobal(_reusableBuf);
                _reusableBuf = Marshal.AllocHGlobal(size);
                _reusableCap = size;
            }
            return _reusableBuf;
        }

        public bool Connect() {
            lock (_usbLock) {
                Disconnect();
                IPortableDeviceManager mgr = null;
                IPortableDevice dev = null;
                IPortableDeviceValues info = null;
                try {
                    mgr = (IPortableDeviceManager)new PortableDeviceManagerCoClass();
                    mgr.RefreshDeviceList();
                    uint count = 0;
                    mgr.GetDevices(IntPtr.Zero, ref count);
                    if (count == 0) return false;

                    string foundId = null, foundName = "Nintendo Switch 2";
                    IntPtr arrPtr = Marshal.AllocHGlobal((int)count * IntPtr.Size);
                    try {
                        for (int i = 0; i < (int)count; i++) Marshal.WriteIntPtr(arrPtr, i * IntPtr.Size, IntPtr.Zero);
                        if (mgr.GetDevices(arrPtr, ref count) < 0) return false;
                        for (uint i = 0; i < count; i++) {
                            IntPtr p = Marshal.ReadIntPtr(arrPtr, (int)i * IntPtr.Size);
                            if (p == IntPtr.Zero) continue;
                            string id = Marshal.PtrToStringUni(p);
                            if (string.IsNullOrEmpty(id)) continue;

                            uint fnLen = 0;
                            mgr.GetDeviceFriendlyName(id, IntPtr.Zero, ref fnLen);
                            string fn = "";
                            if (fnLen > 0) {
                                IntPtr fp = Marshal.AllocHGlobal((int)fnLen * 2);
                                try {
                                    if (mgr.GetDeviceFriendlyName(id, fp, ref fnLen) == 0)
                                        fn = Marshal.PtrToStringUni(fp) ?? "";
                                } finally { Marshal.FreeHGlobal(fp); }
                            }

                            string upId = id.ToUpperInvariant(), upFn = fn.ToUpperInvariant();
                            if ((upId.Contains("VID_057E") && upId.Contains("PID_201D")) ||
                                upFn.Contains("SWITCH 2") || upFn.Contains("KAI-MTP") || upFn.Contains("OUNCEMTP")) {
                                foundId = id;
                                if (!string.IsNullOrEmpty(fn)) foundName = fn;
                                break;
                            }
                        }
                    } finally {
                        for (int i = 0; i < (int)count; i++) {
                            IntPtr p = Marshal.ReadIntPtr(arrPtr, i * IntPtr.Size);
                            if (p != IntPtr.Zero) Marshal.FreeCoTaskMem(p);
                        }
                        Marshal.FreeHGlobal(arrPtr);
                    }
                    if (foundId == null) return false;

                    dev = (IPortableDevice)new PortableDeviceFTMCoClass();
                    info = NewVals();
                    info.SetStringValue(ref PK_CLI_NAME, "Kai-MTP PC");
                    info.SetUnsignedIntegerValue(ref PK_CLI_MAJ, 3);
                    info.SetUnsignedIntegerValue(ref PK_CLI_MIN, 0);
                    info.SetUnsignedIntegerValue(ref PK_CLI_REV, 0);
                    if (dev.Open(foundId, info) < 0) {
                        ReleaseCom(dev);
                        return false;
                    }

                    _dev = dev;
                    dev = null;
                    FriendlyName = foundName;
                    return true;
                } finally {
                    ReleaseCom(info);
                    ReleaseCom(dev);
                    ReleaseCom(mgr);
                }
            }
        }

        public void Disconnect() {
            lock (_usbLock) {
                if (_dev != null) {
                    try { _dev.Close(); } catch {}
                    try { Marshal.ReleaseComObject(_dev); } catch {}
                    _dev = null;
                }
                FriendlyName = null;
            }
        }

        static string DescribeRc(uint rc) {
            if (rc == 0x200Cu) return "SD card is full (0x200C)";
            if (rc == 0xA809u) return "File exceeds 4 GiB FAT32 limit (0xA809)";
            if (rc == 0x200Fu) return "Access denied on SD card (0x200F)";
            return "rc=0x" + rc.ToString("X4");
        }

        public uint[] ExecNoData(uint opcode, params uint[] ps) {
            lock (_usbLock) {
                if (_dev == null) throw new IOException("USB not connected");
                IPortableDeviceValues p = null, res = null;
                IPortableDevicePropVariantCollection opParams = null, rcol = null;
                try {
                    p = NewVals();
                    opParams = MakeParams(ps);
                    p.SetGuidValue(ref PK_CMD_CAT, ref CAT_MTPEXT);
                    p.SetUnsignedIntegerValue(ref PK_CMD_ID, CMD_EXEC_NODATA);
                    p.SetUnsignedIntegerValue(ref PK_OP_CODE, opcode);
                    p.SetIPortableDevicePropVariantCollectionValue(ref PK_OP_PARAMS, opParams);
                    int hr = CheckHr(_dev.SendCommand(0, p, out res), res);
                    if (hr < 0) throw new IOException("USB cmd 0x" + opcode.ToString("X4") + " hr=0x" + hr.ToString("X8"));
                    uint rc = 0;
                    res.GetUnsignedIntegerValue(ref PK_RESP_CODE, out rc);
                    if (rc != RC_OK) throw new IOException("USB cmd 0x" + opcode.ToString("X4") + ": " + DescribeRc(rc));

                    var outList = new List<uint>();
                    if (res.GetIPortableDevicePropVariantCollectionValue(ref PK_RESP_PARAMS, out rcol) == 0 && rcol != null) {
                        uint n = 0;
                        rcol.GetCount(ref n);
                        for (uint i = 0; i < n; i++) {
                            var pv = new PROPVARIANT();
                            if (rcol.GetAt(i, ref pv) == 0) outList.Add(pv.ulVal);
                        }
                    }
                    return outList.ToArray();
                } finally {
                    ReleaseCom(rcol);
                    ReleaseCom(res);
                    ReleaseCom(opParams);
                    ReleaseCom(p);
                }
            }
        }

        public void ExecWrite(uint opcode, byte[] data, int offsetInBuf, int len, Action<int> onProgress, CancellationToken ct, params uint[] ps) {
            lock (_usbLock) {
                if (_dev == null) throw new IOException("USB not connected");
                IPortableDeviceValues p = null, res = null, ep = null, eres = null;
                IPortableDevicePropVariantCollection opParams = null;
                try {
                    p = NewVals();
                    opParams = MakeParams(ps);
                    p.SetGuidValue(ref PK_CMD_CAT, ref CAT_MTPEXT);
                    p.SetUnsignedIntegerValue(ref PK_CMD_ID, CMD_EXEC_WRITE);
                    p.SetUnsignedIntegerValue(ref PK_OP_CODE, opcode);
                    p.SetIPortableDevicePropVariantCollectionValue(ref PK_OP_PARAMS, opParams);
                    p.SetUnsignedLargeIntegerValue(ref PK_TOTAL_SIZE, (ulong)len);

                    int hr = CheckHr(_dev.SendCommand(0, p, out res), res);
                    if (hr < 0) throw new IOException("USB write init hr=0x" + hr.ToString("X8"));

                    string ctx;
                    if (res.GetStringValue(ref PK_XFER_CTX, out ctx) < 0 || string.IsNullOrEmpty(ctx))
                        throw new IOException("USB missing transfer context");

                    uint sliceSz = _maxSliceSz;
                    if ((ulong)len < sliceSz && len > 0) sliceSz = (uint)len;
                    IntPtr nbuf = EnsureNativeBuf((int)Math.Max(sliceSz, 1u));

                    int pos = 0;
                    while (pos < len) {
                        ct.ThrowIfCancellationRequested();
                        int n = Math.Min((int)sliceSz, len - pos);
                        Marshal.Copy(data, offsetInBuf + pos, nbuf, n);
                        IPortableDeviceValues wp = null, wres = null;
                        try {
                            wp = NewVals();
                            wp.SetGuidValue(ref PK_CMD_CAT, ref CAT_MTPEXT);
                            wp.SetUnsignedIntegerValue(ref PK_CMD_ID, CMD_WRITE_DATA);
                            wp.SetStringValue(ref PK_XFER_CTX, ctx);
                            wp.SetBufferValue(ref PK_XFER_DATA, nbuf, (uint)n);
                            wp.SetUnsignedIntegerValue(ref PK_TO_WRITE, (uint)n);

                            hr = CheckHr(_dev.SendCommand(0, wp, out wres), wres);
                            if (hr < 0) throw new IOException("USB write data hr=0x" + hr.ToString("X8"));
                            uint written = (uint)n;
                            wres.GetUnsignedIntegerValue(ref PK_BYTES_WRITTEN, out written);
                            if (written == 0) throw new IOException("USB zero bytes written");
                            pos += (int)written;
                            if (onProgress != null) onProgress((int)written);
                        } finally {
                            ReleaseCom(wres);
                            ReleaseCom(wp);
                        }
                    }

                    ep = NewVals();
                    ep.SetGuidValue(ref PK_CMD_CAT, ref CAT_MTPEXT);
                    ep.SetUnsignedIntegerValue(ref PK_CMD_ID, CMD_END_XFER);
                    ep.SetStringValue(ref PK_XFER_CTX, ctx);
                    hr = CheckHr(_dev.SendCommand(0, ep, out eres), eres);
                    if (hr < 0) throw new IOException("USB write end hr=0x" + hr.ToString("X8"));
                    uint rc = 0;
                    eres.GetUnsignedIntegerValue(ref PK_RESP_CODE, out rc);
                    if (rc != RC_OK) throw new IOException("USB write failed: " + DescribeRc(rc));
                } finally {
                    ReleaseCom(eres);
                    ReleaseCom(ep);
                    ReleaseCom(res);
                    ReleaseCom(opParams);
                    ReleaseCom(p);
                }
            }
        }

        // Streaming double-buffered USB write: overlaps PC disk reads with USB 3.0 DMA,
        // uses 4 MiB WPD slices, zero LOH allocations, and releases every COM object immediately.
        public void WriteChunkStream(int slot, long fileOffset, FileStream fs, int len,
                                     byte[] ioBufA, byte[] ioBufB, Action<int> onProgress, CancellationToken ct) {
            lock (_usbLock) {
                if (_dev == null) throw new IOException("USB not connected");
                ulong o = (ulong)fileOffset;
                IPortableDeviceValues p = null, res = null, ep = null, eres = null;
                IPortableDevicePropVariantCollection opParams = null;
                try {
                    p = NewVals();
                    opParams = MakeParams((uint)slot, (uint)(o & 0xFFFFFFFFUL), (uint)(o >> 32), (uint)len);
                    p.SetGuidValue(ref PK_CMD_CAT, ref CAT_MTPEXT);
                    p.SetUnsignedIntegerValue(ref PK_CMD_ID, CMD_EXEC_WRITE);
                    p.SetUnsignedIntegerValue(ref PK_OP_CODE, OP_WRITE_CHUNK);
                    p.SetIPortableDevicePropVariantCollectionValue(ref PK_OP_PARAMS, opParams);
                    p.SetUnsignedLargeIntegerValue(ref PK_TOTAL_SIZE, (ulong)len);

                    int hr = CheckHr(_dev.SendCommand(0, p, out res), res);
                    if (hr < 0) throw new IOException("USB write init hr=0x" + hr.ToString("X8"));

                    string ctx;
                    if (res.GetStringValue(ref PK_XFER_CTX, out ctx) < 0 || string.IsNullOrEmpty(ctx))
                        throw new IOException("USB missing transfer context");

                    int sliceSz = (int)Math.Min((ulong)_maxSliceSz, (ulong)Math.Min(ioBufA.Length, len));
                    if (sliceSz < 1) sliceSz = 1;
                    IntPtr nbuf = EnsureNativeBuf(sliceSz);

                    fs.Seek(fileOffset, SeekOrigin.Begin);
                    Func<byte[], int, int> readExact = (dst, want) => {
                        int g = 0;
                        while (g < want) {
                            int r = fs.Read(dst, g, want - g);
                            if (r <= 0) throw new EndOfStreamException();
                            g += r;
                        }
                        return g;
                    };

                    int pos = 0;
                    byte[] curBuf = ioBufA, nextBuf = ioBufB;
                    int curN = Math.Min(sliceSz, len);
                    readExact(curBuf, curN);

                    while (pos < len) {
                        ct.ThrowIfCancellationRequested();
                        int nextPos = pos + curN;
                        int nextN = nextPos < len ? Math.Min(sliceSz, len - nextPos) : 0;
                        Task<int> prefetch = nextN > 0 ? Task.Run(() => readExact(nextBuf, nextN)) : null;

                        int sentInSlice = 0;
                        try {
                            while (sentInSlice < curN) {
                                ct.ThrowIfCancellationRequested();
                                int n = Math.Min(sliceSz, curN - sentInSlice);
                                Marshal.Copy(curBuf, sentInSlice, nbuf, n);
                                IPortableDeviceValues wp = null, wres = null;
                                try {
                                    wp = NewVals();
                                    wp.SetGuidValue(ref PK_CMD_CAT, ref CAT_MTPEXT);
                                    wp.SetUnsignedIntegerValue(ref PK_CMD_ID, CMD_WRITE_DATA);
                                    wp.SetStringValue(ref PK_XFER_CTX, ctx);
                                    wp.SetBufferValue(ref PK_XFER_DATA, nbuf, (uint)n);
                                    wp.SetUnsignedIntegerValue(ref PK_TO_WRITE, (uint)n);

                                    hr = CheckHr(_dev.SendCommand(0, wp, out wres), wres);
                                    if (hr < 0 && sliceSz > 2 * 1024 * 1024 && pos == 0 && sentInSlice == 0) {
                                        _maxSliceSz = 2u * 1024u * 1024u;
                                        sliceSz = (int)_maxSliceSz;
                                        continue;
                                    }
                                    if (hr < 0) throw new IOException("USB write data hr=0x" + hr.ToString("X8"));
                                    uint written = (uint)n;
                                    wres.GetUnsignedIntegerValue(ref PK_BYTES_WRITTEN, out written);
                                    if (written == 0) throw new IOException("USB zero bytes written");
                                    sentInSlice += (int)written;
                                    if (onProgress != null) onProgress((int)written);
                                } finally {
                                    ReleaseCom(wres);
                                    ReleaseCom(wp);
                                }
                            }
                        } finally {
                            if (prefetch != null) { try { prefetch.Wait(); } catch {} }
                        }

                        pos = nextPos;
                        if (prefetch != null) {
                            curN = prefetch.Result;
                            byte[] tmp = curBuf; curBuf = nextBuf; nextBuf = tmp;
                        }
                    }

                    ep = NewVals();
                    ep.SetGuidValue(ref PK_CMD_CAT, ref CAT_MTPEXT);
                    ep.SetUnsignedIntegerValue(ref PK_CMD_ID, CMD_END_XFER);
                    ep.SetStringValue(ref PK_XFER_CTX, ctx);
                    hr = CheckHr(_dev.SendCommand(0, ep, out eres), eres);
                    if (hr < 0) throw new IOException("USB write end hr=0x" + hr.ToString("X8"));
                    uint rc = 0;
                    eres.GetUnsignedIntegerValue(ref PK_RESP_CODE, out rc);
                    if (rc != RC_OK) throw new IOException("USB write failed: " + DescribeRc(rc));
                } finally {
                    ReleaseCom(eres);
                    ReleaseCom(ep);
                    ReleaseCom(res);
                    ReleaseCom(opParams);
                    ReleaseCom(p);
                }
            }
        }

        // Streaming double-buffered USB read: overlaps USB 3.0 DMA with PC disk writes,
        // zero LOH allocations, explicit COM release.
        public void ReadChunkStream(int slot, long fileOffset, FileStream fs, int len,
                                    byte[] ioBufA, byte[] ioBufB, Action<int> onProgress, CancellationToken ct) {
            lock (_usbLock) {
                if (_dev == null) throw new IOException("USB not connected");
                ulong o = (ulong)fileOffset;
                IPortableDeviceValues p = null, res = null, ep = null, eres = null;
                IPortableDevicePropVariantCollection opParams = null;
                Task pendingWrite = null;
                try {
                    p = NewVals();
                    opParams = MakeParams((uint)slot, (uint)(o & 0xFFFFFFFFUL), (uint)(o >> 32), (uint)len);
                    p.SetGuidValue(ref PK_CMD_CAT, ref CAT_MTPEXT);
                    p.SetUnsignedIntegerValue(ref PK_CMD_ID, CMD_EXEC_READ);
                    p.SetUnsignedIntegerValue(ref PK_OP_CODE, OP_READ_CHUNK);
                    p.SetIPortableDevicePropVariantCollectionValue(ref PK_OP_PARAMS, opParams);

                    int hr = CheckHr(_dev.SendCommand(0, p, out res), res);
                    if (hr < 0) throw new IOException("USB read init hr=0x" + hr.ToString("X8"));

                    string ctx;
                    if (res.GetStringValue(ref PK_XFER_CTX, out ctx) < 0 || string.IsNullOrEmpty(ctx))
                        throw new IOException("USB missing read context");

                    ulong total = 0;
                    res.GetUnsignedLargeIntegerValue(ref PK_TOTAL_SIZE, out total);
                    uint sliceSz = (uint)Math.Min((ulong)_maxSliceSz, (ulong)ioBufA.Length);
                    if (total > 0 && total < sliceSz) sliceSz = (uint)total;
                    IntPtr dummy = EnsureNativeBuf((int)Math.Max(sliceSz, 1u));

                    fs.Seek(fileOffset, SeekOrigin.Begin);
                    byte[] curBuf = ioBufA, nextBuf = ioBufB;
                    ulong rem = total;
                    while (rem > 0) {
                        ct.ThrowIfCancellationRequested();
                        uint ask = (uint)Math.Min((ulong)sliceSz, rem);
                        IPortableDeviceValues rp = null, rres = null;
                        uint got = 0;
                        try {
                            rp = NewVals();
                            rp.SetGuidValue(ref PK_CMD_CAT, ref CAT_MTPEXT);
                            rp.SetUnsignedIntegerValue(ref PK_CMD_ID, CMD_READ_DATA);
                            rp.SetStringValue(ref PK_XFER_CTX, ctx);
                            rp.SetUnsignedIntegerValue(ref PK_TO_READ, ask);
                            rp.SetBufferValue(ref PK_XFER_DATA, dummy, ask);

                            hr = CheckHr(_dev.SendCommand(0, rp, out rres), rres);
                            if (hr < 0 && sliceSz > 2u * 1024u * 1024u && rem == total) {
                                _maxSliceSz = 2u * 1024u * 1024u;
                                sliceSz = _maxSliceSz;
                                continue;
                            }
                            if (hr < 0) throw new IOException("USB read data hr=0x" + hr.ToString("X8"));

                            IntPtr ptr;
                            uint cb;
                            if (rres.GetBufferValue(ref PK_XFER_DATA, out ptr, out cb) < 0)
                                throw new IOException("USB read buffer missing");
                            got = cb;
                            rres.GetUnsignedIntegerValue(ref PK_BYTES_READ, out got);
                            if (got > cb) got = cb;
                            if (got > (uint)curBuf.Length) got = (uint)curBuf.Length;
                            try {
                                if (got > 0) {
                                    Marshal.Copy(ptr, curBuf, 0, (int)got);
                                    if (onProgress != null) onProgress((int)got);
                                }
                            } finally {
                                if (ptr != IntPtr.Zero) Marshal.FreeCoTaskMem(ptr);
                            }
                        } finally {
                            ReleaseCom(rres);
                            ReleaseCom(rp);
                        }
                        if (got == 0) break;
                        rem -= got;

                        if (pendingWrite != null) pendingWrite.GetAwaiter().GetResult();
                        byte[] toWrite = curBuf;
                        int toWriteLen = (int)got;
                        pendingWrite = Task.Run(() => fs.Write(toWrite, 0, toWriteLen));
                        byte[] swap = curBuf; curBuf = nextBuf; nextBuf = swap;
                    }
                    if (pendingWrite != null) { pendingWrite.GetAwaiter().GetResult(); pendingWrite = null; }

                    ep = NewVals();
                    ep.SetGuidValue(ref PK_CMD_CAT, ref CAT_MTPEXT);
                    ep.SetUnsignedIntegerValue(ref PK_CMD_ID, CMD_END_XFER);
                    ep.SetStringValue(ref PK_XFER_CTX, ctx);
                    hr = CheckHr(_dev.SendCommand(0, ep, out eres), eres);
                    if (hr < 0) throw new IOException("USB read end hr=0x" + hr.ToString("X8"));
                    uint rc = 0;
                    eres.GetUnsignedIntegerValue(ref PK_RESP_CODE, out rc);
                    if (rc != RC_OK) throw new IOException("USB read failed: " + DescribeRc(rc));
                } finally {
                    if (pendingWrite != null) { try { pendingWrite.Wait(); } catch {} }
                    ReleaseCom(eres);
                    ReleaseCom(ep);
                    ReleaseCom(res);
                    ReleaseCom(opParams);
                    ReleaseCom(p);
                }
            }
        }

        public byte[] ExecRead(uint opcode, Action<int> onProgress, CancellationToken ct, params uint[] ps) {
            lock (_usbLock) {
                if (_dev == null) throw new IOException("USB not connected");
                IPortableDeviceValues p = null, res = null, ep = null, eres = null;
                IPortableDevicePropVariantCollection opParams = null;
                try {
                    p = NewVals();
                    opParams = MakeParams(ps);
                    p.SetGuidValue(ref PK_CMD_CAT, ref CAT_MTPEXT);
                    p.SetUnsignedIntegerValue(ref PK_CMD_ID, CMD_EXEC_READ);
                    p.SetUnsignedIntegerValue(ref PK_OP_CODE, opcode);
                    p.SetIPortableDevicePropVariantCollectionValue(ref PK_OP_PARAMS, opParams);

                    int hr = CheckHr(_dev.SendCommand(0, p, out res), res);
                    if (hr < 0) throw new IOException("USB read init hr=0x" + hr.ToString("X8"));

                    string ctx;
                    if (res.GetStringValue(ref PK_XFER_CTX, out ctx) < 0 || string.IsNullOrEmpty(ctx))
                        throw new IOException("USB missing read context");

                    ulong total = 0;
                    res.GetUnsignedLargeIntegerValue(ref PK_TOTAL_SIZE, out total);
                    uint sliceSz = _maxSliceSz;
                    if (total > 0 && total < sliceSz) sliceSz = (uint)total;
                    IntPtr dummy = EnsureNativeBuf((int)Math.Max(sliceSz, 1u));

                    byte[] outBuf = new byte[total];
                    int outPos = 0;
                    ulong rem = total;
                    while (rem > 0) {
                        ct.ThrowIfCancellationRequested();
                        uint ask = (uint)Math.Min((ulong)sliceSz, rem);
                        IPortableDeviceValues rp = null, rres = null;
                        uint got = 0;
                        try {
                            rp = NewVals();
                            rp.SetGuidValue(ref PK_CMD_CAT, ref CAT_MTPEXT);
                            rp.SetUnsignedIntegerValue(ref PK_CMD_ID, CMD_READ_DATA);
                            rp.SetStringValue(ref PK_XFER_CTX, ctx);
                            rp.SetUnsignedIntegerValue(ref PK_TO_READ, ask);
                            rp.SetBufferValue(ref PK_XFER_DATA, dummy, ask);

                            hr = CheckHr(_dev.SendCommand(0, rp, out rres), rres);
                            if (hr < 0) throw new IOException("USB read data hr=0x" + hr.ToString("X8"));

                            IntPtr ptr;
                            uint cb;
                            if (rres.GetBufferValue(ref PK_XFER_DATA, out ptr, out cb) < 0)
                                throw new IOException("USB read buffer missing");
                            got = cb;
                            rres.GetUnsignedIntegerValue(ref PK_BYTES_READ, out got);
                            if (got > cb) got = cb;
                            if ((ulong)outPos + got > total) got = (uint)(total - (ulong)outPos);
                            try {
                                if (got > 0) {
                                    Marshal.Copy(ptr, outBuf, outPos, (int)got);
                                    outPos += (int)got;
                                    if (onProgress != null) onProgress((int)got);
                                }
                            } finally {
                                if (ptr != IntPtr.Zero) Marshal.FreeCoTaskMem(ptr);
                            }
                        } finally {
                            ReleaseCom(rres);
                            ReleaseCom(rp);
                        }
                        if (got == 0) break;
                        rem -= got;
                    }

                    ep = NewVals();
                    ep.SetGuidValue(ref PK_CMD_CAT, ref CAT_MTPEXT);
                    ep.SetUnsignedIntegerValue(ref PK_CMD_ID, CMD_END_XFER);
                    ep.SetStringValue(ref PK_XFER_CTX, ctx);
                    hr = CheckHr(_dev.SendCommand(0, ep, out eres), eres);
                    if (hr < 0) throw new IOException("USB read end hr=0x" + hr.ToString("X8"));
                    uint rc = 0;
                    eres.GetUnsignedIntegerValue(ref PK_RESP_CODE, out rc);
                    if (rc != RC_OK) throw new IOException("USB read failed: " + DescribeRc(rc));
                    if (outPos < outBuf.Length) Array.Resize(ref outBuf, outPos);
                    return outBuf;
                } finally {
                    ReleaseCom(eres);
                    ReleaseCom(ep);
                    ReleaseCom(res);
                    ReleaseCom(opParams);
                    ReleaseCom(p);
                }
            }
        }

        public void SetPath(string path) {
            byte[] b = Encoding.UTF8.GetBytes(path);
            ExecWrite(OP_SET_PATH, b, 0, b.Length, null, CancellationToken.None);
        }

        public Tuple<int, long> OpenSlot(string path, long totalSize, bool readOnly) {
            SetPath(path);
            ulong t = (ulong)Math.Max(0L, totalSize);
            uint[] r = ExecNoData(OP_OPEN, readOnly ? 1u : 0u, (uint)(t & 0xFFFFFFFFUL), (uint)(t >> 32));
            int slot = r.Length >= 1 ? (int)r[0] : -1;
            long sz = r.Length >= 3 ? (long)((ulong)r[1] | ((ulong)r[2] << 32)) : 0;
            return Tuple.Create(slot, sz);
        }

        public void CommitSlot(int slot) { ExecNoData(OP_COMMIT, (uint)slot); }
        public void AbortSlot(int slot)  { try { ExecNoData(OP_ABORT, (uint)slot); } catch {} }

        public string GetInfoJson() { return Encoding.UTF8.GetString(ExecRead(OP_INFO, null, CancellationToken.None)); }
        public string ListDirJson(string path) { SetPath(path); return Encoding.UTF8.GetString(ExecRead(OP_LIST, null, CancellationToken.None)); }
        public void Mkdir(string path) { SetPath(path); ExecNoData(OP_MKDIR); }
        public void Delete(string path) { SetPath(path); ExecNoData(OP_DELETE); }

        public void Dispose() {
            Disconnect();
            if (_reusableBuf != IntPtr.Zero) {
                Marshal.FreeHGlobal(_reusableBuf);
                _reusableBuf = IntPtr.Zero;
                _reusableCap = 0;
            }
        }
    }

    // =========================================================================
    // 2. High-Speed HTTP / Multi-Stream / Hybrid Engine
    // =========================================================================
    enum TransferMode { Hybrid = 0, NetOnly = 1, UsbOnly = 2 }
    enum AppLang { En = 0, It = 1 }
    enum OverwriteAction { Overwrite, OverwriteAll, Skip, Cancel }

    class SdEntry {
        public string Name;
        public bool IsDir;
        public long Size;
    }

    class SwitchInfo {
        public string Version;
        public long SdFree;
        public long SdTotal;
        public int UsbMps;
        public string NetUrl;
        public string TcpProfile;
    }

    static class NetHttp {
        static NetHttp() {
            ServicePointManager.DefaultConnectionLimit = 16;
            ServicePointManager.Expect100Continue = false;
            ServicePointManager.UseNagleAlgorithm = false;
        }

        public static string EncodeUrlPath(string remotePath) {
            string[] parts = remotePath.Split('/');
            var sb = new StringBuilder();
            foreach (string part in parts) {
                if (part.Length == 0) continue;
                sb.Append('/');
                sb.Append(Uri.EscapeDataString(part));
            }
            return sb.Length > 0 ? sb.ToString() : "/";
        }

        public static string DiscoverLanIp(int timeoutMs = 800) {
            try {
                using (var udp = new UdpClient()) {
                    udp.EnableBroadcast = true;
                    udp.Client.ReceiveTimeout = timeoutMs;
                    byte[] msg = Encoding.ASCII.GetBytes("KAIMTP_DISCOVER");
                    udp.Send(msg, msg.Length, new IPEndPoint(IPAddress.Broadcast, 8081));
                    var ep = new IPEndPoint(IPAddress.Any, 0);
                    byte[] resp = udp.Receive(ref ep);
                    string s = Encoding.ASCII.GetString(resp);
                    if (s.StartsWith("KAIMTP_HERE") || s.StartsWith("OUNCEMTP_HERE")) return ep.Address.ToString();
                }
            } catch {}
            return null;
        }

        static HttpWebRequest MakeReq(string url, string method, int timeoutMs = 30000) {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = method;
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = 60000;
            req.KeepAlive = false;
            req.ServicePoint.UseNagleAlgorithm = false;
            return req;
        }

        static HttpWebResponse GetResp(HttpWebRequest req) {
            try {
                return (HttpWebResponse)req.GetResponse();
            } catch (WebException wex) {
                var r = wex.Response as HttpWebResponse;
                if (r != null) {
                    string body = "";
                    try {
                        using (r)
                        using (var sr = new StreamReader(r.GetResponseStream(), Encoding.UTF8))
                            body = sr.ReadToEnd().Trim();
                    } catch {}
                    int code = (int)r.StatusCode;
                    if (!string.IsNullOrEmpty(body))
                        throw new IOException(string.Format("HTTP {0}: {1}", code, body));
                    throw new IOException("HTTP " + code + " " + r.StatusDescription);
                }
                throw;
            }
        }

        public static string GetString(string url, int timeoutMs = 6000) {
            var req = MakeReq(url, "GET", timeoutMs);
            using (var resp = GetResp(req))
            using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                return sr.ReadToEnd();
        }

        public static string RequestJson(string url, string method) {
            var req = MakeReq(url, method, 10000);
            req.ContentLength = 0;
            using (var resp = GetResp(req))
            using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                return sr.ReadToEnd();
        }

        public static void PutStream(string url, Stream src, long len, Action<int> onProg, CancellationToken ct) {
            var req = MakeReq(url, "PUT", 30000);
            req.AllowWriteStreamBuffering = false;
            req.ContentLength = len;
            req.ContentType = "application/octet-stream";
            using (var rs = req.GetRequestStream()) {
                byte[] buf = new byte[256 * 1024];
                long rem = len;
                while (rem > 0) {
                    ct.ThrowIfCancellationRequested();
                    int r = src.Read(buf, 0, (int)Math.Min(buf.Length, rem));
                    if (r <= 0) break;
                    rs.Write(buf, 0, r);
                    rem -= r;
                    if (onProg != null) onProg(r);
                }
            }
            using (var resp = GetResp(req)) {
                if ((int)resp.StatusCode >= 300) throw new IOException("HTTP " + (int)resp.StatusCode);
            }
        }

        public static void PutBytes(string url, byte[] data, int len, Action<int> onProg, CancellationToken ct) {
            using (var ms = new MemoryStream(data, 0, len, false))
                PutStream(url, ms, len, onProg, ct);
        }

        public static int GetRangeInto(string url, long start, long end, byte[] dstBuf, Action<int> onProg, CancellationToken ct) {
            var req = MakeReq(url, "GET", 30000);
            req.AddRange(start, end);
            using (var resp = GetResp(req))
            using (var s = resp.GetResponseStream()) {
                int expected = (int)(end - start + 1);
                int got = 0;
                while (got < expected) {
                    ct.ThrowIfCancellationRequested();
                    int r = s.Read(dstBuf, got, expected - got);
                    if (r <= 0) throw new EndOfStreamException("Download interrupted");
                    got += r;
                    if (onProg != null) onProg(r);
                }
                return got;
            }
        }

        public static void UploadTar(string baseUrl, string remoteDir, string localRoot, List<string> relFiles,
                                     Action<int> onProg, CancellationToken ct) {
            string tmpTar = Path.GetTempFileName();
            try {
                using (var fs = File.Create(tmpTar)) {
                    byte[] hdr = new byte[512];
                    byte[] io = new byte[256 * 1024];
                    foreach (string rel in relFiles) {
                        ct.ThrowIfCancellationRequested();
                        string full = Path.Combine(localRoot, rel);
                        var fi = new FileInfo(full);
                        string arc = rel.Replace('\\', '/');
                        byte[] nameBytes = Encoding.UTF8.GetBytes(arc);
                        if (nameBytes.Length > 100) {
                            Array.Clear(hdr, 0, 512);
                            Encoding.ASCII.GetBytes("././@LongLink").CopyTo(hdr, 0);
                            Encoding.ASCII.GetBytes("0000644\0").CopyTo(hdr, 100);
                            Encoding.ASCII.GetBytes("0000000\0").CopyTo(hdr, 108);
                            Encoding.ASCII.GetBytes("0000000\0").CopyTo(hdr, 116);
                            Encoding.ASCII.GetBytes(Convert.ToString(nameBytes.Length + 1, 8).PadLeft(11, '0') + "\0").CopyTo(hdr, 124);
                            Encoding.ASCII.GetBytes("00000000000\0").CopyTo(hdr, 136);
                            hdr[156] = (byte)'L';
                            Encoding.ASCII.GetBytes("ustar\0").CopyTo(hdr, 257);
                            Encoding.ASCII.GetBytes("00").CopyTo(hdr, 263);
                            WriteTarChecksum(hdr);
                            fs.Write(hdr, 0, 512);
                            fs.Write(nameBytes, 0, nameBytes.Length);
                            fs.WriteByte(0);
                            int lpad = (512 - ((nameBytes.Length + 1) & 511)) & 511;
                            if (lpad > 0) fs.Write(new byte[lpad], 0, lpad);
                        }
                        Array.Clear(hdr, 0, 512);
                        Array.Copy(nameBytes, 0, hdr, 0, Math.Min(nameBytes.Length, 100));
                        Encoding.ASCII.GetBytes("0000644\0").CopyTo(hdr, 100);
                        Encoding.ASCII.GetBytes("0000000\0").CopyTo(hdr, 108);
                        Encoding.ASCII.GetBytes("0000000\0").CopyTo(hdr, 116);
                        Encoding.ASCII.GetBytes(Convert.ToString(fi.Length, 8).PadLeft(11, '0') + "\0").CopyTo(hdr, 124);
                        Encoding.ASCII.GetBytes("00000000000\0").CopyTo(hdr, 136);
                        hdr[156] = (byte)'0';
                        Encoding.ASCII.GetBytes("ustar\0").CopyTo(hdr, 257);
                        Encoding.ASCII.GetBytes("00").CopyTo(hdr, 263);
                        WriteTarChecksum(hdr);
                        fs.Write(hdr, 0, 512);

                        using (var src = File.OpenRead(full)) {
                            int r;
                            while ((r = src.Read(io, 0, io.Length)) > 0) fs.Write(io, 0, r);
                        }
                        int pad = (int)((512 - (fi.Length & 511)) & 511);
                        if (pad > 0) fs.Write(new byte[pad], 0, pad);
                    }
                    fs.Write(new byte[1024], 0, 1024);
                }

                long tarLen = new FileInfo(tmpTar).Length;
                string url = baseUrl + "/api/tar?path=" + Uri.EscapeDataString(remoteDir);
                var req = MakeReq(url, "POST", 60000);
                req.AllowWriteStreamBuffering = false;
                req.ContentLength = tarLen;
                req.ContentType = "application/x-tar";
                using (var rs = req.GetRequestStream())
                using (var fs = File.OpenRead(tmpTar)) {
                    byte[] buf = new byte[256 * 1024];
                    int r;
                    while ((r = fs.Read(buf, 0, buf.Length)) > 0) {
                        ct.ThrowIfCancellationRequested();
                        rs.Write(buf, 0, r);
                        if (onProg != null) onProg(r);
                    }
                }
                using (var resp = GetResp(req)) {
                    if ((int)resp.StatusCode >= 300) throw new IOException("Tar HTTP " + (int)resp.StatusCode);
                }
            } finally {
                try { File.Delete(tmpTar); } catch {}
            }
        }

        static void WriteTarChecksum(byte[] hdr) {
            for (int i = 148; i < 156; i++) hdr[i] = (byte)' ';
            int sum = 0;
            for (int i = 0; i < 512; i++) sum += hdr[i];
            Encoding.ASCII.GetBytes(Convert.ToString(sum, 8).PadLeft(6, '0') + "\0 ").CopyTo(hdr, 148);
        }
    }

    // =========================================================================
    // 3. Custom Modern Controls (Gradient Progress Bar & Emblem Badge)
    // =========================================================================
    static class GfxUtil {
        public static GraphicsPath RoundedRect(Rectangle r, int radius) {
            var path = new GraphicsPath();
            int d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            if (d <= 0) { path.AddRectangle(r); return path; }
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    sealed class KaiProgressBar : Control {
        int _val;
        public int Value {
            get { return _val; }
            set {
                int clamped = Math.Max(0, Math.Min(100, value));
                if (_val != clamped) { _val = clamped; Invalidate(); }
            }
        }

        public KaiProgressBar() {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Height = 14;
        }

        protected override void OnPaint(PaintEventArgs e) {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : Color.FromArgb(17, 24, 39));

            var track = new Rectangle(0, 0, Width - 1, Height - 1);
            int rad = Math.Max(3, Height / 2);
            using (var tp = GfxUtil.RoundedRect(track, rad))
            using (var tb = new SolidBrush(Color.FromArgb(11, 18, 32)))
            using (var bp = new Pen(Color.FromArgb(36, 50, 74), 1f)) {
                g.FillPath(tb, tp);
                g.DrawPath(bp, tp);
            }

            if (_val > 0 && Width > 6) {
                int fw = Math.Max(Height, (int)Math.Round((Width - 2) * (_val / 100.0)));
                if (fw > Width - 2) fw = Width - 2;
                var fill = new Rectangle(1, 1, fw, Height - 2);
                using (var fp = GfxUtil.RoundedRect(fill, Math.Max(2, (Height - 2) / 2)))
                using (var br = new LinearGradientBrush(new Rectangle(0, 0, Math.Max(Width, 2), Height),
                                                        Color.FromArgb(56, 189, 248),
                                                        Color.FromArgb(16, 185, 129),
                                                        LinearGradientMode.Horizontal)) {
                    g.FillPath(br, fp);
                }
            }
        }
    }

    sealed class KaiLogoBadge : Control {
        public KaiLogoBadge() {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            Size = new Size(34, 34);
        }

        protected override void OnPaint(PaintEventArgs e) {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            g.Clear(Parent != null ? Parent.BackColor : Color.FromArgb(17, 24, 39));

            var rect = new Rectangle(1, 1, Width - 2, Height - 2);
            using (var path = GfxUtil.RoundedRect(rect, 9))
            using (var br = new LinearGradientBrush(rect, Color.FromArgb(56, 189, 248), Color.FromArgb(16, 185, 129), 45f)) {
                g.FillPath(br, path);
            }
            using (var f = new Font("Segoe UI", 14.5f, FontStyle.Bold))
            using (var b = new SolidBrush(Color.FromArgb(8, 12, 20))) {
                var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                g.DrawString("K", f, b, new RectangleF(0, 1, Width, Height), sf);
            }
        }
    }

    sealed class KaiGrid : DataGridView {
        public KaiGrid() {
            DoubleBuffered = true;
        }
    }

    // =========================================================================
    // 4. Modern Dark-Mode Windows Desktop GUI (EN default / IT selectable)
    // =========================================================================
    class MainForm : Form {
        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr hwnd, string subAppName, string subIdList);

        static readonly Color C_BG       = Color.FromArgb(8, 12, 20);
        static readonly Color C_CARD     = Color.FromArgb(17, 24, 39);
        static readonly Color C_CARD2    = Color.FromArgb(24, 35, 56);
        static readonly Color C_HOVER    = Color.FromArgb(34, 48, 76);
        static readonly Color C_ROW_ALT  = Color.FromArgb(20, 29, 47);
        static readonly Color C_BORDER   = Color.FromArgb(38, 52, 76);
        static readonly Color C_CYAN     = Color.FromArgb(56, 189, 248);
        static readonly Color C_EMERALD  = Color.FromArgb(16, 185, 129);
        static readonly Color C_INDIGO   = Color.FromArgb(139, 92, 246);
        static readonly Color C_RED      = Color.FromArgb(239, 68, 68);
        static readonly Color C_RED_BG   = Color.FromArgb(64, 22, 30);
        static readonly Color C_TEXT     = Color.FromArgb(241, 245, 249);
        static readonly Color C_DIM      = Color.FromArgb(148, 163, 184);
        static readonly Color C_MUTE     = Color.FromArgb(90, 105, 128);

        readonly WpdClient _usb = new WpdClient();
        readonly JavaScriptSerializer _json = new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 };
        readonly ToolTip _tips = new ToolTip { InitialDelay = 250, AutoPopDelay = 7000 };

        TransferMode _mode = TransferMode.Hybrid;
        AppLang _lang = AppLang.En; // Default: English
        string _netBaseUrl = "";
        string _curDir = "/";
        SwitchInfo _lastInfo;
        bool _busy = false;
        CancellationTokenSource _cts;

        // UI controls
        TextBox _txtIp;
        Label _lblIp, _lblUsbBadge, _lblNetBadge, _lblSdSpace, _lblPath, _lblCount;
        Button _btnHybrid, _btnNet, _btnUsb, _btnLang, _btnUp, _btnRefresh;
        Button _btnDetect, _btnConnect, _btnUploadFile, _btnUploadDir, _btnDownload, _btnMkdir, _btnDelete, _btnBench, _btnCancel;
        KaiGrid _gridFiles;
        ContextMenuStrip _ctxMenu;
        ToolStripMenuItem _miOpenDl, _miMkdir, _miDelete, _miRefresh;
        KaiProgressBar _progBar;
        Label _lblProgTitle, _lblProgSpeed, _lblProgSub;
        TextBox _txtLog;

        string T(string en, string it) { return _lang == AppLang.It ? it : en; }

        public MainForm() {
            AutoScaleMode = AutoScaleMode.None;
            Text = "Kai-MTP v3.0 Turbo — Switch 2 File Transfer";
            Size = new Size(1040, 770);
            MinimumSize = new Size(960, 660);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = C_BG;
            ForeColor = C_TEXT;
            Font = new Font("Segoe UI", 9.5f);
            AllowDrop = true;
            KeyPreview = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch {}

            BuildUi();
            ApplyLanguage();
            DragEnter += OnDragEnter;
            DragDrop += OnDragDrop;
            KeyDown += OnFormKeyDown;
            HandleCreated += (s, e) => EnableDarkChrome();
            Shown += async (s, e) => { EnableDarkChrome(); await AutoDetectAsync(); };
            FormClosing += (s, e) => { if (_cts != null) _cts.Cancel(); _usb.Dispose(); };
        }

        void EnableDarkChrome() {
            try {
                int v = 1;
                DwmSetWindowAttribute(Handle, 20, ref v, sizeof(int)); // Win11 / Win10 20H1+
                DwmSetWindowAttribute(Handle, 19, ref v, sizeof(int)); // Win10 1903 fallback
            } catch {}
            try {
                if (_txtLog != null && _txtLog.IsHandleCreated) SetWindowTheme(_txtLog.Handle, "DarkMode_Explorer", null);
                if (_gridFiles != null && _gridFiles.IsHandleCreated) {
                    SetWindowTheme(_gridFiles.Handle, "DarkMode_Explorer", null);
                    foreach (Control c in _gridFiles.Controls) {
                        if (c.IsHandleCreated) SetWindowTheme(c.Handle, "DarkMode_Explorer", null);
                    }
                }
            } catch {}
        }

        Button MakeBtn(string text, Color bg, Color fg, int w, int h, Color? border = null) {
            var b = new Button {
                Text = text, BackColor = bg, ForeColor = fg,
                FlatStyle = FlatStyle.Flat, Width = w, Height = h,
                Cursor = Cursors.Hand, Font = new Font("Segoe UI Semibold", 9.2f),
                TabStop = false
            };
            b.FlatAppearance.BorderColor = border ?? C_BORDER;
            b.FlatAppearance.BorderSize = 1;
            b.FlatAppearance.MouseOverBackColor = bg == C_CARD2 ? C_HOVER : ControlPaint.Light(bg, 0.14f);
            b.FlatAppearance.MouseDownBackColor = ControlPaint.Dark(bg, 0.08f);
            return b;
        }

        void BuildUi() {
            int cw = ClientSize.Width;

            // ---- Top Header & Connection Panel ----
            var top = new Panel { Dock = DockStyle.Top, Width = cw, Height = 166, BackColor = C_CARD };
            top.Paint += (s, e) => {
                using (var br = new LinearGradientBrush(new Rectangle(0, top.Height - 2, Math.Max(top.Width, 2), 2),
                                                        C_CYAN, C_EMERALD, LinearGradientMode.Horizontal)) {
                    e.Graphics.FillRectangle(br, 0, top.Height - 2, top.Width, 2);
                }
            };

            var logo = new KaiLogoBadge { Location = new Point(16, 10) };
            var lblTitle = new Label {
                Text = "Kai-MTP", Font = new Font("Segoe UI", 16f, FontStyle.Bold),
                ForeColor = C_TEXT, AutoSize = true, Location = new Point(58, 10)
            };
            var lblBadge = new Label {
                Text = "v3.0 TURBO", Font = new Font("Segoe UI", 8.2f, FontStyle.Bold),
                ForeColor = C_CYAN, BackColor = Color.FromArgb(20, 52, 78),
                AutoSize = false, Size = new Size(80, 22), TextAlign = ContentAlignment.MiddleCenter,
                Location = new Point(162, 16)
            };
            var lblSubBrand = new Label {
                Text = "Switch 2 High-Speed Transfer", Font = new Font("Segoe UI", 9.0f),
                ForeColor = C_DIM, AutoSize = true, Location = new Point(252, 18)
            };

            _btnLang = MakeBtn("EN | IT", C_CARD2, C_CYAN, 88, 28, Color.FromArgb(30, 82, 114));
            _btnLang.Location = new Point(cw - 16 - 88, 12);
            _btnLang.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _btnLang.Click += (s, e) => {
                _lang = (_lang == AppLang.En) ? AppLang.It : AppLang.En;
                ApplyLanguage();
            };

            // Dedicated non-overlapping 3-column live telemetry bar
            var statusRow = new TableLayoutPanel {
                Location = new Point(16, 52), Width = cw - 32, Height = 26,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                BackColor = C_BG, ColumnCount = 3, RowCount = 1, Padding = new Padding(10, 2, 10, 2)
            };
            statusRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30f));
            statusRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42f));
            statusRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 28f));

            _lblUsbBadge = new Label {
                ForeColor = C_DIM, Dock = DockStyle.Fill, AutoEllipsis = true, UseMnemonic = false,
                TextAlign = ContentAlignment.MiddleLeft, Font = new Font("Segoe UI Semibold", 9.0f)
            };
            _lblNetBadge = new Label {
                ForeColor = C_DIM, Dock = DockStyle.Fill, AutoEllipsis = true, UseMnemonic = false,
                TextAlign = ContentAlignment.MiddleLeft, Font = new Font("Segoe UI Semibold", 9.0f)
            };
            _lblSdSpace = new Label {
                ForeColor = C_TEXT, Dock = DockStyle.Fill, AutoEllipsis = true, UseMnemonic = false,
                TextAlign = ContentAlignment.MiddleRight, Font = new Font("Segoe UI Semibold", 9.0f)
            };
            statusRow.Controls.Add(_lblUsbBadge, 0, 0);
            statusRow.Controls.Add(_lblNetBadge, 1, 0);
            statusRow.Controls.Add(_lblSdSpace, 2, 0);

            // Row 3: IP + Connect + Auto-Find + Right-aligned Mode Segmented Buttons
            _lblIp = new Label { ForeColor = C_DIM, AutoSize = true, Location = new Point(16, 91) };
            _txtIp = new TextBox {
                Location = new Point(102, 87), Width = 148, BackColor = C_BG, ForeColor = C_TEXT,
                BorderStyle = BorderStyle.FixedSingle, Font = new Font("Consolas", 10.5f)
            };
            _txtIp.KeyDown += async (s, e) => {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; await ConnectManualAsync(); }
            };

            _btnConnect = MakeBtn("", C_CARD2, C_TEXT, 86, 28);
            _btnConnect.Location = new Point(258, 86);
            _btnConnect.Click += async (s, e) => await ConnectManualAsync();

            _btnDetect = MakeBtn("", C_CYAN, Color.Black, 130, 28, C_CYAN);
            _btnDetect.Location = new Point(352, 86);
            _btnDetect.Click += async (s, e) => await AutoDetectAsync();

            int usbX = cw - 16 - 112;
            int netX = usbX - 8 - 112;
            int hybX = netX - 8 - 166;

            _btnHybrid = MakeBtn("", C_EMERALD, Color.Black, 166, 30, C_EMERALD);
            _btnHybrid.Location = new Point(hybX, 85);
            _btnHybrid.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _btnHybrid.Click += (s, e) => SetMode(TransferMode.Hybrid, true);

            _btnNet = MakeBtn("", C_CARD2, C_TEXT, 112, 30);
            _btnNet.Location = new Point(netX, 85);
            _btnNet.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _btnNet.Click += (s, e) => SetMode(TransferMode.NetOnly, true);

            _btnUsb = MakeBtn("", C_CARD2, C_TEXT, 112, 30);
            _btnUsb.Location = new Point(usbX, 85);
            _btnUsb.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _btnUsb.Click += (s, e) => SetMode(TransferMode.UsbOnly, true);

            // Row 4: Action Toolbar
            _btnUploadFile = MakeBtn("", C_CYAN, Color.Black, 126, 30, C_CYAN);
            _btnUploadFile.Location = new Point(16, 124);
            _btnUploadFile.Click += async (s, e) => await PickUploadFilesAsync();

            _btnUploadDir = MakeBtn("", C_CARD2, C_TEXT, 138, 30);
            _btnUploadDir.Location = new Point(150, 124);
            _btnUploadDir.Click += async (s, e) => await PickUploadFolderAsync();

            _btnDownload = MakeBtn("", C_CARD2, C_CYAN, 130, 30, Color.FromArgb(30, 82, 114));
            _btnDownload.Location = new Point(296, 124);
            _btnDownload.Click += async (s, e) => await DownloadSelectedAsync();

            _btnMkdir = MakeBtn("", C_CARD2, C_TEXT, 122, 30);
            _btnMkdir.Location = new Point(434, 124);
            _btnMkdir.Click += async (s, e) => await CreateFolderAsync();

            _btnDelete = MakeBtn("", C_CARD2, C_RED, 86, 30, Color.FromArgb(95, 36, 44));
            _btnDelete.Location = new Point(564, 124);
            _btnDelete.Click += async (s, e) => await DeleteSelectedAsync();

            _btnRefresh = MakeBtn("", C_CARD2, C_TEXT, 92, 30);
            _btnRefresh.Location = new Point(658, 124);
            _btnRefresh.Click += async (s, e) => await RefreshDirAsync();

            _btnBench = MakeBtn("", C_INDIGO, Color.White, 116, 30, C_INDIGO);
            _btnBench.Location = new Point(cw - 16 - 116, 124);
            _btnBench.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _btnBench.Click += async (s, e) => await RunBenchmarkAsync();

            top.Controls.AddRange(new Control[] {
                logo, lblTitle, lblBadge, lblSubBrand, _btnLang, statusRow,
                _lblIp, _txtIp, _btnConnect, _btnDetect, _btnHybrid, _btnNet, _btnUsb,
                _btnUploadFile, _btnUploadDir, _btnDownload, _btnMkdir, _btnDelete, _btnRefresh, _btnBench
            });

            // ---- Bottom Telemetry & Activity Log Panel ----
            var bottom = new Panel { Dock = DockStyle.Bottom, Width = cw, Height = 190, BackColor = C_CARD };
            bottom.Paint += (s, e) => {
                using (var p = new Pen(C_BORDER, 1f)) e.Graphics.DrawLine(p, 0, 0, bottom.Width, 0);
            };

            _lblProgTitle = new Label {
                ForeColor = C_TEXT, Font = new Font("Segoe UI Semibold", 10f),
                AutoSize = true, UseMnemonic = false, Location = new Point(16, 12)
            };
            _btnCancel = MakeBtn("", C_CARD2, C_MUTE, 90, 28, C_BORDER);
            _btnCancel.Location = new Point(cw - 16 - 90, 10);
            _btnCancel.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _btnCancel.Enabled = false;
            _btnCancel.Paint += (s, e) => {
                if (!_btnCancel.Enabled) {
                    using (var bg = new SolidBrush(C_CARD2)) e.Graphics.FillRectangle(bg, _btnCancel.ClientRectangle);
                    using (var p = new Pen(C_BORDER)) e.Graphics.DrawRectangle(p, 0, 0, _btnCancel.Width - 1, _btnCancel.Height - 1);
                    TextRenderer.DrawText(e.Graphics, _btnCancel.Text, _btnCancel.Font, _btnCancel.ClientRectangle,
                        C_MUTE, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }
            };
            _btnCancel.Click += (s, e) => { if (_cts != null) _cts.Cancel(); };

            _lblProgSpeed = new Label {
                Text = "", ForeColor = C_CYAN, Font = new Font("Segoe UI", 12.5f, FontStyle.Bold),
                AutoSize = false, Size = new Size(170, 26), TextAlign = ContentAlignment.MiddleRight,
                Location = new Point(cw - 16 - 90 - 14 - 170, 11),
                Anchor = AnchorStyles.Top | AnchorStyles.Right
            };

            _progBar = new KaiProgressBar {
                Location = new Point(16, 44), Width = cw - 32, Height = 14,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            _lblProgSub = new Label {
                ForeColor = C_DIM, AutoSize = true, UseMnemonic = false, Location = new Point(16, 65),
                Font = new Font("Segoe UI", 9.0f)
            };

            _txtLog = new TextBox {
                Location = new Point(16, 92), Width = cw - 32, Height = 86,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom,
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
                BackColor = C_BG, ForeColor = C_DIM, BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Consolas", 8.8f)
            };

            bottom.Controls.AddRange(new Control[] { _lblProgTitle, _lblProgSpeed, _btnCancel, _progBar, _lblProgSub, _txtLog });

            // ---- Center SD Card Explorer Panel ----
            var center = new Panel { Dock = DockStyle.Fill, BackColor = C_BG, Padding = new Padding(16, 10, 16, 10) };

            var pathBar = new Panel { Dock = DockStyle.Top, Height = 34, BackColor = C_BG };
            _btnUp = MakeBtn("", C_CARD2, C_TEXT, 74, 26);
            _btnUp.Location = new Point(0, 3);
            _btnUp.Click += async (s, e) => await GoUpDirAsync();

            _lblPath = new Label {
                Text = "sdmc:/", ForeColor = C_CYAN, Font = new Font("Consolas", 10.5f, FontStyle.Bold),
                AutoSize = true, UseMnemonic = false, Location = new Point(86, 7)
            };
            _lblCount = new Label {
                Text = "", ForeColor = C_DIM, Font = new Font("Segoe UI", 9.0f),
                Dock = DockStyle.Right, Width = 160, TextAlign = ContentAlignment.MiddleRight
            };
            pathBar.Controls.AddRange(new Control[] { _btnUp, _lblPath, _lblCount });

            // Context menu for file list
            _ctxMenu = new ContextMenuStrip { BackColor = C_CARD2, ForeColor = C_TEXT, ShowImageMargin = false };
            _miOpenDl = new ToolStripMenuItem { ForeColor = C_TEXT };
            _miOpenDl.Click += async (s, e) => await ActivateSelectedItemAsync();
            _miMkdir = new ToolStripMenuItem { ForeColor = C_TEXT };
            _miMkdir.Click += async (s, e) => await CreateFolderAsync();
            _miDelete = new ToolStripMenuItem { ForeColor = C_RED };
            _miDelete.Click += async (s, e) => await DeleteSelectedAsync();
            _miRefresh = new ToolStripMenuItem { ForeColor = C_CYAN };
            _miRefresh.Click += async (s, e) => await RefreshDirAsync();
            _ctxMenu.Items.AddRange(new ToolStripItem[] { _miOpenDl, _miMkdir, new ToolStripSeparator(), _miDelete, new ToolStripSeparator(), _miRefresh });

            _gridFiles = new KaiGrid {
                Dock = DockStyle.Fill,
                BackgroundColor = C_CARD,
                BorderStyle = BorderStyle.FixedSingle,
                CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
                GridColor = Color.FromArgb(26, 36, 56),
                RowHeadersVisible = false,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                AllowUserToResizeColumns = false,
                ReadOnly = true,
                MultiSelect = true,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                EnableHeadersVisualStyles = false,
                ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None,
                ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
                ColumnHeadersHeight = 32,
                AllowDrop = true,
                ContextMenuStrip = _ctxMenu,
                ScrollBars = ScrollBars.Vertical
            };
            _gridFiles.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle {
                BackColor = Color.FromArgb(14, 22, 38),
                ForeColor = C_DIM,
                SelectionBackColor = Color.FromArgb(14, 22, 38),
                SelectionForeColor = C_DIM,
                Font = new Font("Segoe UI Semibold", 8.8f),
                Padding = new Padding(8, 0, 8, 0),
                Alignment = DataGridViewContentAlignment.MiddleLeft
            };
            _gridFiles.DefaultCellStyle = new DataGridViewCellStyle {
                BackColor = C_CARD,
                ForeColor = C_TEXT,
                SelectionBackColor = Color.FromArgb(24, 58, 86),
                SelectionForeColor = Color.White,
                Font = new Font("Segoe UI", 10f),
                Padding = new Padding(8, 0, 8, 0)
            };
            _gridFiles.AlternatingRowsDefaultCellStyle = new DataGridViewCellStyle {
                BackColor = C_ROW_ALT,
                ForeColor = C_TEXT,
                SelectionBackColor = Color.FromArgb(24, 58, 86),
                SelectionForeColor = Color.White,
                Font = new Font("Segoe UI", 10f),
                Padding = new Padding(8, 0, 8, 0)
            };
            _gridFiles.RowTemplate.Height = 29;

            var colName = new DataGridViewTextBoxColumn {
                Name = "Name", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, SortMode = DataGridViewColumnSortMode.NotSortable
            };
            var colType = new DataGridViewTextBoxColumn {
                Name = "Type", Width = 110, SortMode = DataGridViewColumnSortMode.NotSortable,
                DefaultCellStyle = new DataGridViewCellStyle { ForeColor = C_DIM, Alignment = DataGridViewContentAlignment.MiddleLeft }
            };
            var colSize = new DataGridViewTextBoxColumn {
                Name = "Size", Width = 140, SortMode = DataGridViewColumnSortMode.NotSortable,
                DefaultCellStyle = new DataGridViewCellStyle { ForeColor = C_DIM, Alignment = DataGridViewContentAlignment.MiddleRight, Padding = new Padding(0, 0, 14, 0) }
            };
            colSize.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleRight;
            colSize.HeaderCell.Style.Padding = new Padding(0, 0, 14, 0);
            _gridFiles.Columns.AddRange(new DataGridViewColumn[] { colName, colType, colSize });

            _gridFiles.CellDoubleClick += async (s, e) => { if (e.RowIndex >= 0) await ActivateSelectedItemAsync(); };
            _gridFiles.CellMouseDown += (s, e) => {
                if (e.Button == MouseButtons.Right && e.RowIndex >= 0) {
                    if (!_gridFiles.Rows[e.RowIndex].Selected) {
                        _gridFiles.ClearSelection();
                        _gridFiles.Rows[e.RowIndex].Selected = true;
                    }
                }
            };
            _gridFiles.KeyDown += async (s, e) => {
                if (e.KeyCode == Keys.Enter && !_busy) { e.Handled = true; await ActivateSelectedItemAsync(); }
            };
            _gridFiles.DragEnter += OnDragEnter;
            _gridFiles.DragDrop += OnDragDrop;

            center.Controls.Add(_gridFiles);
            center.Controls.Add(pathBar);

            Controls.Add(center);
            Controls.Add(bottom);
            Controls.Add(top);
        }

        async void OnFormKeyDown(object sender, KeyEventArgs e) {
            if (_txtIp.Focused) return;
            if (e.KeyCode == Keys.F5 && !_busy) { e.Handled = true; await RefreshDirAsync(); }
            else if (e.KeyCode == Keys.Delete && !_busy) { e.Handled = true; await DeleteSelectedAsync(); }
            else if (e.KeyCode == Keys.Back && !_busy) { e.Handled = true; await GoUpDirAsync(); }
            else if (e.Control && e.KeyCode == Keys.U && !_busy) { e.Handled = true; await PickUploadFilesAsync(); }
            else if (e.KeyCode == Keys.Escape && _busy && _cts != null) { e.Handled = true; _cts.Cancel(); }
        }

        async Task GoUpDirAsync() {
            if (_busy || _curDir == "/") return;
            int idx = _curDir.TrimEnd('/').LastIndexOf('/');
            _curDir = idx <= 0 ? "/" : _curDir.Substring(0, idx);
            await RefreshDirAsync();
        }

        List<SdEntry> GetSelectedEntries() {
            var items = new List<SdEntry>();
            foreach (DataGridViewRow row in _gridFiles.SelectedRows) {
                var e = row.Tag as SdEntry;
                if (e != null) items.Add(e);
            }
            items.Reverse();
            return items;
        }

        async Task ActivateSelectedItemAsync() {
            if (_busy) return;
            var sel = GetSelectedEntries();
            if (sel.Count == 0) return;
            var ent = sel[0];
            if (ent.IsDir) {
                _curDir = JoinRemote(_curDir, ent.Name);
                await RefreshDirAsync();
            } else {
                await DownloadSelectedAsync();
            }
        }

        void ApplyLanguage() {
            _btnLang.Text       = _lang == AppLang.En ? "Lang: EN" : "Ling: IT";
            _lblIp.Text         = T("Switch 2 IP:", "IP Switch 2:");
            _btnConnect.Text    = T("Connect", "Connetti");
            _btnDetect.Text     = T("Find Switch 2", "Trova Switch 2");
            _btnHybrid.Text     = T("USB + Net (HYBRID)", "USB + Rete (HYBRID)");
            _btnNet.Text        = T("Net Only", "Solo Rete");
            _btnUsb.Text        = T("USB Only", "Solo USB");
            _btnUploadFile.Text = T("+ Upload Files", "+ Carica File");
            _btnUploadDir.Text  = T("+ Upload Folder", "+ Carica Cartella");
            _btnDownload.Text   = T("Download to PC", "Scarica su PC");
            _btnMkdir.Text      = T("+ New Folder", "+ Nuova Cartella");
            _btnDelete.Text     = T("Delete", "Elimina");
            _btnRefresh.Text    = T("Refresh", "Aggiorna");
            _btnBench.Text      = "Benchmark";
            _btnCancel.Text     = T("Cancel", "Annulla");
            _btnUp.Text         = T(".. Up", ".. Su");

            _miOpenDl.Text  = T("Open / Download", "Apri / Scarica");
            _miMkdir.Text   = T("New Folder...", "Nuova Cartella...");
            _miDelete.Text  = T("Delete", "Elimina");
            _miRefresh.Text = T("Refresh (F5)", "Aggiorna (F5)");

            _gridFiles.Columns[0].HeaderText = T("NAME  (DRAG & DROP FILES OR FOLDERS HERE)", "NOME  (TRASCINA QUI FILE O CARTELLE DAL PC)");
            _gridFiles.Columns[1].HeaderText = T("TYPE", "TIPO");
            _gridFiles.Columns[2].HeaderText = T("SIZE", "DIMENSIONE");

            _tips.SetToolTip(_btnHybrid, T("Combines USB 3.0 + 4 parallel Wi-Fi/LAN streams on the same file (fastest!)",
                                           "Somma cavo USB 3.0 + 4 flussi Wi-Fi/LAN sullo stesso file (piu veloce!)"));
            _tips.SetToolTip(_btnNet,    T("Wireless / Ethernet transfer with 4 parallel TCP streams + fast folder .tar",
                                           "Trasferimento Wi-Fi / LAN con 4 flussi TCP paralleli + .tar veloce per cartelle"));
            _tips.SetToolTip(_btnUsb,    T("Direct USB 3.0 / 2.0 streaming — works completely offline with no Wi-Fi",
                                           "Streaming diretto via cavo USB 3.0 / 2.0 — funziona anche senza Wi-Fi"));
            _tips.SetToolTip(_btnBench,  T("Runs an upload + download speed test with SHA-256 integrity verification",
                                           "Esegue un test di velocita upload + download con verifica integrita SHA-256"));

            if (!_busy) {
                _lblProgTitle.Text = T("Drag & drop files or folders here to start transferring",
                                       "Trascina qui file o cartelle per iniziare il trasferimento");
                _lblProgSub.Text   = T("Ready.  Shortcuts: F5 Refresh  •  Backspace Up  •  Del Delete",
                                       "Pronto.  Scorciatoie: F5 Aggiorna  •  Backspace Su  •  Canc Elimina");
            }
            UpdateModeButtons();
            UpdateConnectionBadges(_lastInfo);
            _gridFiles.Invalidate();
        }

        void Log(string msg) {
            if (InvokeRequired) { BeginInvoke((Action)(() => Log(msg))); return; }
            _txtLog.AppendText("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + msg + "\r\n");
        }

        void SetMode(TransferMode m, bool userClick) {
            _mode = m;
            if (userClick && (m == TransferMode.UsbOnly || m == TransferMode.Hybrid) && !_usb.IsConnected) {
                if (_usb.Connect()) UpdateConnectionBadges(_lastInfo);
            }
            UpdateModeButtons();
            Log(T("Mode selected: ", "Modalita selezionata: ") + ModeLabel(m));
        }

        string ModeLabel(TransferMode m) {
            if (m == TransferMode.Hybrid)  return T("USB + Net (HYBRID)", "USB + Rete (HYBRID)");
            if (m == TransferMode.NetOnly) return T("Net Only (Wi-Fi / LAN)", "Solo Rete (Wi-Fi / LAN)");
            return T("USB Only (Cable)", "Solo USB (Cavo)");
        }

        void UpdateModeButtons() {
            bool hy = _mode == TransferMode.Hybrid;
            bool nt = _mode == TransferMode.NetOnly;
            bool ub = _mode == TransferMode.UsbOnly;

            _btnHybrid.BackColor = hy ? C_EMERALD : C_CARD2;
            _btnHybrid.ForeColor = hy ? Color.Black : C_TEXT;
            _btnHybrid.FlatAppearance.BorderColor = hy ? C_EMERALD : C_BORDER;

            _btnNet.BackColor = nt ? C_CYAN : C_CARD2;
            _btnNet.ForeColor = nt ? Color.Black : C_TEXT;
            _btnNet.FlatAppearance.BorderColor = nt ? C_CYAN : C_BORDER;

            _btnUsb.BackColor = ub ? C_INDIGO : C_CARD2;
            _btnUsb.ForeColor = ub ? Color.White : C_TEXT;
            _btnUsb.FlatAppearance.BorderColor = ub ? C_INDIGO : C_BORDER;
        }

        void SetBusy(bool busy) {
            _busy = busy;
            _btnDetect.Enabled     = !busy;
            _btnConnect.Enabled    = !busy;
            _btnHybrid.Enabled     = !busy;
            _btnNet.Enabled        = !busy;
            _btnUsb.Enabled        = !busy;
            _btnUploadFile.Enabled = !busy;
            _btnUploadDir.Enabled  = !busy;
            _btnDownload.Enabled   = !busy;
            _btnMkdir.Enabled      = !busy;
            _btnDelete.Enabled     = !busy;
            _btnRefresh.Enabled    = !busy;
            _btnUp.Enabled         = !busy;
            _btnBench.Enabled      = !busy;
            _btnCancel.Enabled     = busy;
            _btnCancel.BackColor   = busy ? C_RED : C_CARD2;
            _btnCancel.ForeColor   = busy ? Color.White : C_MUTE;
            _btnCancel.FlatAppearance.BorderColor = busy ? C_RED : C_BORDER;
            _btnCancel.Invalidate();
        }

        static string FmtSize(long n) {
            if (n >= (1L << 30)) return (n / (double)(1L << 30)).ToString("F2") + " GiB";
            if (n >= (1L << 20)) return (n / (double)(1L << 20)).ToString("F1") + " MiB";
            if (n >= 1024)       return (n / 1024.0).ToString("F1") + " KiB";
            return n + " B";
        }

        static string JoinRemote(string a, string b) {
            a = "/" + a.Trim('/');
            b = b.Trim('/');
            if (string.IsNullOrEmpty(b)) return a;
            return a == "/" ? "/" + b : a + "/" + b;
        }

        SwitchInfo ParseInfo(string json) {
            var d = _json.Deserialize<Dictionary<string, object>>(json);
            var si = new SwitchInfo();
            if (d.ContainsKey("version"))     si.Version    = Convert.ToString(d["version"]);
            if (d.ContainsKey("sd_free"))     si.SdFree     = Convert.ToInt64(d["sd_free"]);
            if (d.ContainsKey("sd_total"))    si.SdTotal    = Convert.ToInt64(d["sd_total"]);
            if (d.ContainsKey("usb_mps"))     si.UsbMps     = Convert.ToInt32(d["usb_mps"]);
            if (d.ContainsKey("net_url"))     si.NetUrl     = Convert.ToString(d["net_url"]);
            if (d.ContainsKey("tcp_profile")) si.TcpProfile = Convert.ToString(d["tcp_profile"]);
            return si;
        }

        // ---- Discovery & Connection ----
        async Task AutoDetectAsync() {
            if (_busy) return;
            SetBusy(true);
            Log(T("Searching for Switch 2 (USB + LAN UDP :8081)...", "Ricerca Switch 2 (USB + LAN UDP :8081)..."));
            try {
                string foundIp = null;
                SwitchInfo info = null;

                await Task.Run(() => {
                    if (_usb.Connect()) {
                        try {
                            info = ParseInfo(_usb.GetInfoJson());
                            if (!string.IsNullOrEmpty(info.NetUrl)) {
                                Uri u;
                                if (Uri.TryCreate(info.NetUrl, UriKind.Absolute, out u)) foundIp = u.Host;
                            }
                        } catch {}
                    }
                    if (string.IsNullOrEmpty(foundIp)) {
                        foundIp = NetHttp.DiscoverLanIp(900);
                    }
                    if (!string.IsNullOrEmpty(foundIp)) {
                        try {
                            info = ParseInfo(NetHttp.GetString("http://" + foundIp + ":8080/api/info", 2500));
                        } catch {
                            foundIp = null;
                        }
                    }
                });

                _netBaseUrl = string.IsNullOrEmpty(foundIp) ? "" : ("http://" + foundIp + ":8080");
                if (!string.IsNullOrEmpty(foundIp)) _txtIp.Text = foundIp;
                _lastInfo = info;
                UpdateConnectionBadges(info);

                if (_usb.IsConnected && !string.IsNullOrEmpty(_netBaseUrl)) SetMode(TransferMode.Hybrid, false);
                else if (!string.IsNullOrEmpty(_netBaseUrl)) SetMode(TransferMode.NetOnly, false);
                else if (_usb.IsConnected) SetMode(TransferMode.UsbOnly, false);

                if (_usb.IsConnected || !string.IsNullOrEmpty(_netBaseUrl)) {
                    SetBusy(false);
                    await RefreshDirAsync();
                    return;
                } else {
                    Log(T("No Switch 2 found. Open Kai-MTP v3.0 on Switch 2 and click 'Find Switch 2'.",
                          "Nessuna Switch 2 trovata. Apri Kai-MTP v3.0 sulla Switch 2 e clicca 'Trova Switch 2'."));
                }
            } finally {
                SetBusy(false);
            }
        }

        async Task ConnectManualAsync() {
            string ip = _txtIp.Text.Trim().Replace("http://", "").TrimEnd('/');
            if (string.IsNullOrEmpty(ip)) { await AutoDetectAsync(); return; }
            if (!ip.Contains(":")) ip += ":8080";
            SetBusy(true);
            try {
                SwitchInfo info = null;
                await Task.Run(() => {
                    _usb.Connect();
                    info = ParseInfo(NetHttp.GetString("http://" + ip + "/api/info", 4000));
                });
                _netBaseUrl = "http://" + ip;
                _lastInfo = info;
                UpdateConnectionBadges(info);
                if (_usb.IsConnected) SetMode(TransferMode.Hybrid, false);
                else if (_mode == TransferMode.UsbOnly) SetMode(TransferMode.NetOnly, false);
                Log(T("Connected to ", "Connesso a ") + _netBaseUrl);
                SetBusy(false);
                await RefreshDirAsync();
            } catch (Exception ex) {
                Log(T("Connection failed: ", "Connessione fallita: ") + ex.Message);
                SetBusy(false);
            }
        }

        void UpdateConnectionBadges(SwitchInfo info) {
            if (InvokeRequired) { BeginInvoke((Action)(() => UpdateConnectionBadges(info))); return; }
            if (_usb.IsConnected) {
                string spd = (info != null && info.UsbMps >= 1024) ? "USB 3.0" : "USB 2.0";
                _lblUsbBadge.Text = T("● USB: Connected (", "● USB: Connesso (") + spd + ")";
                _lblUsbBadge.ForeColor = C_EMERALD;
            } else {
                _lblUsbBadge.Text = T("○ USB: Not connected", "○ USB: Non collegato");
                _lblUsbBadge.ForeColor = C_DIM;
            }
            if (!string.IsNullOrEmpty(_netBaseUrl)) {
                string tcp = (info != null && !string.IsNullOrEmpty(info.TcpProfile)) ? (" [" + info.TcpProfile + "]") : "";
                _lblNetBadge.Text = T("● Net: ", "● Rete: ") + _netBaseUrl.Replace("http://", "") + tcp;
                _lblNetBadge.ForeColor = C_CYAN;
            } else {
                _lblNetBadge.Text = T("○ Net: Offline", "○ Rete: Offline");
                _lblNetBadge.ForeColor = C_DIM;
            }
            if (info != null && info.SdTotal > 0) {
                _lblSdSpace.Text = "SD: " + FmtSize(info.SdFree) + T(" free / ", " liberi / ") + FmtSize(info.SdTotal);
            } else {
                _lblSdSpace.Text = "SD: -";
            }
        }

        // ---- Directory Listing & File Actions ----
        async Task RefreshDirAsync() {
            if (_busy) return;
            bool canNet = !string.IsNullOrEmpty(_netBaseUrl);
            bool canUsb = _usb.IsConnected;
            if (!canNet && !canUsb) return;
            _lblPath.Text = "sdmc:" + _curDir;
            try {
                SwitchInfo freshInfo = null;
                string json = await Task.Run(() => {
                    bool preferNet = canNet && _mode != TransferMode.UsbOnly;
                    string listJson = preferNet
                        ? NetHttp.GetString(_netBaseUrl + "/api/list?path=" + Uri.EscapeDataString(_curDir), 8000)
                        : (canUsb ? _usb.ListDirJson(_curDir)
                                  : NetHttp.GetString(_netBaseUrl + "/api/list?path=" + Uri.EscapeDataString(_curDir), 8000));
                    try {
                        string infoJson = preferNet
                            ? NetHttp.GetString(_netBaseUrl + "/api/info", 2500)
                            : (canUsb ? _usb.GetInfoJson() : null);
                        if (!string.IsNullOrEmpty(infoJson)) freshInfo = ParseInfo(infoJson);
                    } catch {}
                    return listJson;
                });
                if (freshInfo != null) {
                    _lastInfo = freshInfo;
                    UpdateConnectionBadges(freshInfo);
                }
                var raw = _json.Deserialize<List<Dictionary<string, object>>>(json);
                var list = new List<SdEntry>();
                foreach (var d in raw) {
                    list.Add(new SdEntry {
                        Name = Convert.ToString(d["name"]),
                        IsDir = Convert.ToBoolean(d["is_dir"]),
                        Size = Convert.ToInt64(d["size"])
                    });
                }
                list.Sort((a, b) => a.IsDir != b.IsDir ? (a.IsDir ? -1 : 1) : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

                _gridFiles.SuspendLayout();
                _gridFiles.Rows.Clear();
                foreach (var e in list) {
                    int idx = _gridFiles.Rows.Add(
                        (e.IsDir ? "[DIR]  " : "       ") + e.Name,
                        e.IsDir ? T("Folder", "Cartella") : "File",
                        e.IsDir ? "" : FmtSize(e.Size));
                    var row = _gridFiles.Rows[idx];
                    row.Tag = e;
                    row.Cells[0].Style.ForeColor = e.IsDir ? C_CYAN : C_TEXT;
                }
                _gridFiles.ClearSelection();
                _gridFiles.ResumeLayout();
                _lblCount.Text = list.Count + T(list.Count == 1 ? " item" : " items", list.Count == 1 ? " elemento" : " elementi");
            } catch (Exception ex) {
                Log(T("Error listing folder: ", "Errore lettura cartella: ") + ex.Message);
            }
        }

        async Task CreateFolderAsync() {
            string name = Prompt(T("New Folder", "Nuova Cartella"), T("Folder name:", "Nome della cartella:"));
            if (string.IsNullOrWhiteSpace(name)) return;
            string target = JoinRemote(_curDir, name.Trim());
            try {
                await Task.Run(() => {
                    if (!string.IsNullOrEmpty(_netBaseUrl) && _mode != TransferMode.UsbOnly)
                        NetHttp.RequestJson(_netBaseUrl + "/api/mkdir?path=" + Uri.EscapeDataString(target), "POST");
                    else if (_usb.IsConnected) _usb.Mkdir(target);
                });
                Log(T("Created folder: ", "Creata cartella: ") + target);
                await RefreshDirAsync();
            } catch (Exception ex) { Log("Mkdir error: " + ex.Message); }
        }

        async Task DeleteSelectedAsync() {
            var sel = GetSelectedEntries();
            if (sel.Count == 0) return;
            string q = T("Delete " + sel.Count + " selected item(s) from SD card?",
                         "Eliminare " + sel.Count + " elementi selezionati dalla SD?");
            if (MessageBox.Show(q, T("Confirm", "Conferma"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            var targets = new List<string>();
            foreach (var e in sel) targets.Add(JoinRemote(_curDir, e.Name));
            SetBusy(true);
            try {
                await Task.Run(() => {
                    foreach (string t in targets) {
                        if (!string.IsNullOrEmpty(_netBaseUrl) && _mode != TransferMode.UsbOnly)
                            NetHttp.RequestJson(_netBaseUrl + "/api/delete?path=" + Uri.EscapeDataString(t), "DELETE");
                        else if (_usb.IsConnected) _usb.Delete(t);
                    }
                });
                Log(T("Deleted ", "Eliminati ") + targets.Count + T(" item(s).", " elementi."));
            } catch (Exception ex) { Log(T("Delete error: ", "Errore eliminazione: ") + ex.Message); }
            finally { SetBusy(false); }
            await RefreshDirAsync();
        }

        // ---- Upload / Download Core (HYBRID, NET-ONLY, USB-ONLY) ----
        void UpdateProgressUi(string title, long doneNet, long doneUsb, long total, Stopwatch sw, bool hybrid) {
            if (InvokeRequired) { BeginInvoke((Action)(() => UpdateProgressUi(title, doneNet, doneUsb, total, sw, hybrid))); return; }
            long done = doneNet + doneUsb;
            double dt = Math.Max(sw.Elapsed.TotalSeconds, 0.001);
            double spd = done / dt / (1024.0 * 1024.0);
            int pct = total > 0 ? (int)Math.Min(100, done * 100 / total) : 100;
            _progBar.Value = Math.Max(0, Math.Min(100, pct));
            _lblProgTitle.Text = title;
            _lblProgSpeed.Text = spd.ToString("F1") + " MiB/s";
            string split = hybrid
                ? string.Format("  |  USB {0:F1} + NET {1:F1} MiB/s", doneUsb / dt / 1048576.0, doneNet / dt / 1048576.0)
                : "";
            double remSec = (spd > 0.01 && total > done) ? (total - done) / (spd * 1048576.0) : 0;
            _lblProgSub.Text = string.Format("{0} / {1}  ({2}%){3}   ETA {4}:{5:D2}",
                FmtSize(done), FmtSize(total), pct, split, (int)(remSec / 60), (int)(remSec % 60));
        }

        static bool TryTakeRange(ref long cursor, long total, int wantLen,
                                 ConcurrentQueue<Tuple<long, int>> retryQ, out Tuple<long, int> job) {
            if (retryQ.TryDequeue(out job)) return true;
            while (true) {
                long cur = Interlocked.Read(ref cursor);
                if (cur >= total) { job = null; return false; }
                int len = (int)Math.Min(wantLen, total - cur);
                if (Interlocked.CompareExchange(ref cursor, cur + len, cur) == cur) {
                    job = Tuple.Create(cur, len);
                    return true;
                }
            }
        }

        void UploadFileCore(string localPath, string remotePath, TransferMode mode, CancellationToken ct) {
            long total = new FileInfo(localPath).Length;
            string name = Path.GetFileName(localPath);
            bool useNet = (mode == TransferMode.Hybrid || mode == TransferMode.NetOnly) && !string.IsNullOrEmpty(_netBaseUrl);
            bool useUsb = (mode == TransferMode.Hybrid || mode == TransferMode.UsbOnly) && _usb.IsConnected;
            if (!useNet && !useUsb)
                throw new IOException(T("No active link for the selected mode!", "Nessun collegamento attivo per la modalita scelta!"));

            var sw = Stopwatch.StartNew();
            long doneNet = 0, doneUsb = 0, lastUi = 0;
            Action tick = () => {
                long ms = sw.ElapsedMilliseconds;
                if (ms - Interlocked.Read(ref lastUi) >= 100) {
                    Interlocked.Exchange(ref lastUi, ms);
                    UpdateProgressUi(T("Uploading: ", "Invio: ") + name, Interlocked.Read(ref doneNet), Interlocked.Read(ref doneUsb), total, sw, useNet && useUsb);
                }
            };

            if (useNet && !useUsb && total < 8L * 1024 * 1024) {
                using (var fs = File.OpenRead(localPath)) {
                    NetHttp.PutStream(_netBaseUrl + "/api/upload?path=" + Uri.EscapeDataString(remotePath),
                        fs, total, n => { Interlocked.Add(ref doneNet, n); tick(); }, ct);
                }
                UpdateProgressUi(T("Done: ", "Completato: ") + name, doneNet, 0, total, sw, false);
                Log(string.Format("{0} {1} ({2}) in {3:F2}s ({4:F1} MiB/s)", T("Sent", "Inviato"), name, FmtSize(total), sw.Elapsed.TotalSeconds, total / Math.Max(sw.Elapsed.TotalSeconds, 0.001) / 1048576.0));
                return;
            }

            int slot;
            if (useNet) {
                string j = NetHttp.RequestJson(_netBaseUrl + "/api/open?path=" + Uri.EscapeDataString(remotePath) + "&total=" + total + "&mode=w", "POST");
                slot = Convert.ToInt32(_json.Deserialize<Dictionary<string, object>>(j)["slot"]);
            } else {
                slot = _usb.OpenSlot(remotePath, total, false).Item1;
            }

            bool committed = false;
            try {
                bool isUsb3 = (_lastInfo != null && _lastInfo.UsbMps >= 1024);
                int usbChunkSz = isUsb3 ? (useNet ? (32 * 1024 * 1024) : (64 * 1024 * 1024)) : (8 * 1024 * 1024);
                int netChunkSz = (useUsb && isUsb3) ? (2 * 1024 * 1024) : (4 * 1024 * 1024);
                long cursor = 0;
                var retryQ = new ConcurrentQueue<Tuple<long, int>>();

                var tasks = new List<Task>();
                if (useNet) {
                    for (int i = 0; i < 4; i++) {
                        tasks.Add(Task.Run(() => {
                            byte[] buf = new byte[netChunkSz];
                            using (var fs = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.Read, 256 * 1024)) {
                                Tuple<long, int> job;
                                while (!ct.IsCancellationRequested && TryTakeRange(ref cursor, total, netChunkSz, retryQ, out job)) {
                                    long subOff = job.Item1;
                                    int subRem = job.Item2;
                                    while (subRem > 0 && !ct.IsCancellationRequested) {
                                        int take = Math.Min(netChunkSz, subRem);
                                        fs.Seek(subOff, SeekOrigin.Begin);
                                        int got = 0;
                                        while (got < take) {
                                            int r = fs.Read(buf, got, take - got);
                                            if (r <= 0) throw new EndOfStreamException();
                                            got += r;
                                        }
                                        string u = string.Format("{0}/api/chunk?slot={1}&offset={2}&total={3}", _netBaseUrl, slot, subOff, total);
                                        NetHttp.PutBytes(u, buf, got, n => { Interlocked.Add(ref doneNet, n); tick(); }, ct);
                                        subOff += got;
                                        subRem -= got;
                                    }
                                }
                            }
                        }, ct));
                    }
                }
                if (useUsb) {
                    tasks.Add(Task.Run(() => {
                        byte[] ioA = new byte[4 * 1024 * 1024];
                        byte[] ioB = new byte[4 * 1024 * 1024];
                        using (var fs = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.SequentialScan)) {
                            Tuple<long, int> job;
                            while (!ct.IsCancellationRequested && TryTakeRange(ref cursor, total, usbChunkSz, retryQ, out job)) {
                                try {
                                    _usb.WriteChunkStream(slot, job.Item1, fs, job.Item2, ioA, ioB, n => { Interlocked.Add(ref doneUsb, n); tick(); }, ct);
                                } catch (OperationCanceledException) {
                                    throw;
                                } catch (Exception ex) {
                                    _usb.Disconnect();
                                    UpdateConnectionBadges(_lastInfo);
                                    if (useNet) {
                                        retryQ.Enqueue(job);
                                        Log(T("USB channel paused (" + ex.Message + "), continuing on Net...",
                                              "Canale USB interrotto (" + ex.Message + "), proseguo su Rete..."));
                                        return;
                                    }
                                    throw;
                                }
                            }
                        }
                    }, ct));
                }

                Task.WaitAll(tasks.ToArray());
                ct.ThrowIfCancellationRequested();

                if (!retryQ.IsEmpty || Interlocked.Read(ref cursor) < total) {
                    if (!useNet) throw new IOException("Upload incomplete (USB link lost).");
                    byte[] buf = new byte[netChunkSz];
                    using (var fs = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.Read)) {
                        Tuple<long, int> job;
                        while (!ct.IsCancellationRequested && TryTakeRange(ref cursor, total, netChunkSz, retryQ, out job)) {
                            long subOff = job.Item1;
                            int subRem = job.Item2;
                            while (subRem > 0 && !ct.IsCancellationRequested) {
                                int take = Math.Min(netChunkSz, subRem);
                                fs.Seek(subOff, SeekOrigin.Begin);
                                int got = 0;
                                while (got < take) {
                                    int r = fs.Read(buf, got, take - got);
                                    if (r <= 0) throw new EndOfStreamException();
                                    got += r;
                                }
                                string u = string.Format("{0}/api/chunk?slot={1}&offset={2}&total={3}", _netBaseUrl, slot, subOff, total);
                                NetHttp.PutBytes(u, buf, got, n => { Interlocked.Add(ref doneNet, n); tick(); }, ct);
                                subOff += got;
                                subRem -= got;
                            }
                        }
                    }
                    ct.ThrowIfCancellationRequested();
                }

                if (useNet) NetHttp.RequestJson(_netBaseUrl + "/api/commit?slot=" + slot, "POST");
                else        _usb.CommitSlot(slot);
                committed = true;
            } finally {
                if (!committed) {
                    try {
                        if (useNet) NetHttp.RequestJson(_netBaseUrl + "/api/abort?slot=" + slot, "POST");
                        else        _usb.AbortSlot(slot);
                    } catch {}
                }
            }

            UpdateProgressUi(T("Done: ", "Completato: ") + name, doneNet, doneUsb, total, sw, useNet && useUsb);
            double avg = total / Math.Max(sw.Elapsed.TotalSeconds, 0.001) / 1048576.0;
            Log(string.Format("{0} {1} ({2}) in {3:F2}s — {4:F1} MiB/s [{5}]",
                T("Sent", "Inviato"), name, FmtSize(total), sw.Elapsed.TotalSeconds, avg, ModeLabel(mode)));
        }

        void DownloadFileCore(string remotePath, string localPath, TransferMode mode, CancellationToken ct) {
            bool useNet = (mode == TransferMode.Hybrid || mode == TransferMode.NetOnly) && !string.IsNullOrEmpty(_netBaseUrl);
            bool useUsb = (mode == TransferMode.Hybrid || mode == TransferMode.UsbOnly) && _usb.IsConnected;
            if (!useNet && !useUsb)
                throw new IOException(T("No active link for the selected mode!", "Nessun collegamento attivo per la modalita scelta!"));

            int slot;
            long total;
            if (useNet) {
                string j = NetHttp.RequestJson(_netBaseUrl + "/api/open?path=" + Uri.EscapeDataString(remotePath) + "&mode=r", "POST");
                var d = _json.Deserialize<Dictionary<string, object>>(j);
                slot = Convert.ToInt32(d["slot"]);
                total = Convert.ToInt64(d["size"]);
            } else {
                var t = _usb.OpenSlot(remotePath, 0, true);
                slot = t.Item1;
                total = t.Item2;
            }

            string name = Path.GetFileName(remotePath);
            var sw = Stopwatch.StartNew();
            long doneNet = 0, doneUsb = 0, lastUi = 0;
            Action tick = () => {
                long ms = sw.ElapsedMilliseconds;
                if (ms - Interlocked.Read(ref lastUi) >= 100) {
                    Interlocked.Exchange(ref lastUi, ms);
                    UpdateProgressUi("Download: " + name, Interlocked.Read(ref doneNet), Interlocked.Read(ref doneUsb), total, sw, useNet && useUsb);
                }
            };

            bool ok = false;
            try {
                using (var fs = new FileStream(localPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite))
                    fs.SetLength(total);

                if (total > 0) {
                    bool isUsb3 = (_lastInfo != null && _lastInfo.UsbMps >= 1024);
                    int usbChunkSz = isUsb3 ? (useNet ? (32 * 1024 * 1024) : (64 * 1024 * 1024)) : (8 * 1024 * 1024);
                    int netChunkSz = (useUsb && isUsb3) ? (2 * 1024 * 1024) : (4 * 1024 * 1024);
                    long cursor = 0;
                    var retryQ = new ConcurrentQueue<Tuple<long, int>>();

                    string dlUrl = _netBaseUrl + "/dl" + NetHttp.EncodeUrlPath(remotePath);
                    var tasks = new List<Task>();

                    if (useNet) {
                        for (int i = 0; i < 4; i++) {
                            tasks.Add(Task.Run(() => {
                                byte[] buf = new byte[netChunkSz];
                                using (var fs = new FileStream(localPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite, 256 * 1024)) {
                                    Tuple<long, int> job;
                                    while (!ct.IsCancellationRequested && TryTakeRange(ref cursor, total, netChunkSz, retryQ, out job)) {
                                        long subOff = job.Item1;
                                        int subRem = job.Item2;
                                        while (subRem > 0 && !ct.IsCancellationRequested) {
                                            int take = Math.Min(netChunkSz, subRem);
                                            int got = NetHttp.GetRangeInto(dlUrl, subOff, subOff + take - 1, buf,
                                                n => { Interlocked.Add(ref doneNet, n); tick(); }, ct);
                                            fs.Seek(subOff, SeekOrigin.Begin);
                                            fs.Write(buf, 0, got);
                                            subOff += got;
                                            subRem -= got;
                                        }
                                    }
                                }
                            }, ct));
                        }
                    }
                    if (useUsb) {
                        tasks.Add(Task.Run(() => {
                            byte[] ioA = new byte[4 * 1024 * 1024];
                            byte[] ioB = new byte[4 * 1024 * 1024];
                            using (var fs = new FileStream(localPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite, 1024 * 1024)) {
                                Tuple<long, int> job;
                                while (!ct.IsCancellationRequested && TryTakeRange(ref cursor, total, usbChunkSz, retryQ, out job)) {
                                    try {
                                        _usb.ReadChunkStream(slot, job.Item1, fs, job.Item2, ioA, ioB,
                                            n => { Interlocked.Add(ref doneUsb, n); tick(); }, ct);
                                    } catch (OperationCanceledException) {
                                        throw;
                                    } catch (Exception ex) {
                                        _usb.Disconnect();
                                        UpdateConnectionBadges(_lastInfo);
                                        if (useNet) {
                                            retryQ.Enqueue(job);
                                            Log(T("USB download paused (" + ex.Message + "), continuing on Net...",
                                                  "USB download pausa (" + ex.Message + "), continuo su Rete..."));
                                            return;
                                        }
                                        throw;
                                    }
                                }
                            }
                        }, ct));
                    }
                    Task.WaitAll(tasks.ToArray());
                    ct.ThrowIfCancellationRequested();

                    if (!retryQ.IsEmpty || Interlocked.Read(ref cursor) < total) {
                        if (!useNet) throw new IOException("Download incomplete (USB link lost).");
                        byte[] buf = new byte[netChunkSz];
                        using (var fs = new FileStream(localPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite)) {
                            Tuple<long, int> job;
                            while (!ct.IsCancellationRequested && TryTakeRange(ref cursor, total, netChunkSz, retryQ, out job)) {
                                long subOff = job.Item1;
                                int subRem = job.Item2;
                                while (subRem > 0 && !ct.IsCancellationRequested) {
                                    int take = Math.Min(netChunkSz, subRem);
                                    int got = NetHttp.GetRangeInto(dlUrl, subOff, subOff + take - 1, buf,
                                        n => { Interlocked.Add(ref doneNet, n); tick(); }, ct);
                                    fs.Seek(subOff, SeekOrigin.Begin);
                                    fs.Write(buf, 0, got);
                                    subOff += got;
                                    subRem -= got;
                                }
                            }
                        }
                        ct.ThrowIfCancellationRequested();
                    }
                }
                ok = true;
            } finally {
                try {
                    if (useNet) NetHttp.RequestJson(_netBaseUrl + "/api/commit?slot=" + slot, "POST");
                    else        _usb.CommitSlot(slot);
                } catch {}
                if (!ok) { try { File.Delete(localPath); } catch {} }
            }

            UpdateProgressUi(T("Downloaded: ", "Scaricato: ") + name, doneNet, doneUsb, total, sw, useNet && useUsb);
            double avg = total / Math.Max(sw.Elapsed.TotalSeconds, 0.001) / 1048576.0;
            Log(string.Format("{0} {1} ({2}) in {3:F2}s — {4:F1} MiB/s [{5}]",
                T("Downloaded", "Scaricato"), name, FmtSize(total), sw.Elapsed.TotalSeconds, avg, ModeLabel(mode)));
        }

        List<SdEntry> ListRemoteEntries(string remoteDir, TransferMode mode) {
            var list = new List<SdEntry>();
            bool canNet = !string.IsNullOrEmpty(_netBaseUrl) && mode != TransferMode.UsbOnly;
            string json = canNet
                ? NetHttp.GetString(_netBaseUrl + "/api/list?path=" + Uri.EscapeDataString(remoteDir), 8000)
                : (_usb.IsConnected ? _usb.ListDirJson(remoteDir) : null);
            if (string.IsNullOrEmpty(json)) return list;
            var raw = _json.Deserialize<List<Dictionary<string, object>>>(json);
            foreach (var d in raw) {
                list.Add(new SdEntry {
                    Name = Convert.ToString(d["name"]),
                    IsDir = Convert.ToBoolean(d["is_dir"]),
                    Size = Convert.ToInt64(d["size"])
                });
            }
            return list;
        }

        void CreateRemoteDir(string remoteDir, TransferMode mode) {
            if (!string.IsNullOrEmpty(_netBaseUrl) && mode != TransferMode.UsbOnly)
                NetHttp.RequestJson(_netBaseUrl + "/api/mkdir?path=" + Uri.EscapeDataString(remoteDir), "POST");
            else if (_usb.IsConnected)
                _usb.Mkdir(remoteDir);
        }

        Dictionary<string, long> FetchRemoteDirSizes(string remoteDir, TransferMode mode) {
            var map = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            try {
                foreach (var e in ListRemoteEntries(remoteDir, mode)) {
                    if (!e.IsDir) map[e.Name] = e.Size;
                }
            } catch {}
            return map;
        }

        OverwriteAction AskOverwrite(string displayPath, long existingSize, long newSize) {
            if (InvokeRequired) {
                return (OverwriteAction)Invoke((Func<OverwriteAction>)(() => AskOverwrite(displayPath, existingSize, newSize)));
            }
            using (var f = new Form {
                AutoScaleMode = AutoScaleMode.None,
                Text = T("File already exists", "Il file esiste gia"),
                Width = 480, Height = 196,
                StartPosition = FormStartPosition.CenterParent,
                BackColor = C_CARD, ForeColor = C_TEXT,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false, MinimizeBox = false
            }) {
                var lbl1 = new Label {
                    Text = T("The destination file already exists:", "Il file di destinazione esiste gia:"),
                    Left = 18, Top = 16, AutoSize = true, ForeColor = C_DIM
                };
                var lbl2 = new Label {
                    Text = displayPath,
                    Left = 18, Top = 38, Width = 432, Height = 24,
                    ForeColor = C_CYAN, Font = new Font("Segoe UI Semibold", 10f), AutoEllipsis = true
                };
                var lbl3 = new Label {
                    Text = string.Format(T("Existing: {0}   ->   New: {1}", "Esistente: {0}   ->   Nuovo: {1}"),
                                         FmtSize(existingSize), FmtSize(newSize)),
                    Left = 18, Top = 68, AutoSize = true, ForeColor = C_TEXT
                };

                OverwriteAction choice = OverwriteAction.Cancel;
                var bOver = MakeBtn(T("Overwrite", "Sovrascrivi"), C_CYAN, Color.Black, 102, 32, C_CYAN);
                bOver.Location = new Point(18, 108);
                bOver.Click += (s, e) => { choice = OverwriteAction.Overwrite; f.Close(); };

                var bAll = MakeBtn(T("Overwrite All", "Sovrascrivi tutti"), C_EMERALD, Color.Black, 122, 32, C_EMERALD);
                bAll.Location = new Point(128, 108);
                bAll.Click += (s, e) => { choice = OverwriteAction.OverwriteAll; f.Close(); };

                var bSkip = MakeBtn(T("Skip", "Salta"), C_CARD2, C_TEXT, 86, 32);
                bSkip.Location = new Point(258, 108);
                bSkip.Click += (s, e) => { choice = OverwriteAction.Skip; f.Close(); };

                var bCancel = MakeBtn(T("Cancel", "Annulla"), C_RED_BG, C_TEXT, 94, 32, C_RED);
                bCancel.Location = new Point(352, 108);
                bCancel.Click += (s, e) => { choice = OverwriteAction.Cancel; f.Close(); };

                f.Controls.AddRange(new Control[] { lbl1, lbl2, lbl3, bOver, bAll, bSkip, bCancel });
                f.AcceptButton = bOver;
                f.CancelButton = bCancel;
                f.ShowDialog(this);
                return choice;
            }
        }

        async Task UploadPathsAsync(string[] paths) {
            if (_busy || paths == null || paths.Length == 0) return;
            SetBusy(true);
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            var mode = _mode;
            string destDir = _curDir;
            try {
                await Task.Run(() => {
                    bool overwriteAll = false;
                    var dirCache = new Dictionary<string, Dictionary<string, long>>(StringComparer.OrdinalIgnoreCase);
                    Func<string, Dictionary<string, long>> getDir = d => {
                        Dictionary<string, long> m;
                        if (!dirCache.TryGetValue(d, out m)) {
                            m = FetchRemoteDirSizes(d, mode);
                            dirCache[d] = m;
                        }
                        return m;
                    };
                    Func<string, long, bool> checkRemoteOverwrite = (rpath, newSz) => {
                        if (overwriteAll) return true;
                        int slash = rpath.LastIndexOf('/');
                        string rdir = slash <= 0 ? "/" : rpath.Substring(0, slash);
                        string rname = slash >= 0 ? rpath.Substring(slash + 1) : rpath;
                        long oldSz;
                        if (!getDir(rdir).TryGetValue(rname, out oldSz)) return true;
                        var act = AskOverwrite("sdmc:" + rpath, oldSz, newSz);
                        if (act == OverwriteAction.Cancel) throw new OperationCanceledException();
                        if (act == OverwriteAction.Skip) {
                            Log(T("Skipped existing file: ", "File esistente saltato: ") + rpath);
                            return false;
                        }
                        if (act == OverwriteAction.OverwriteAll) overwriteAll = true;
                        return true;
                    };

                    foreach (string p in paths) {
                        ct.ThrowIfCancellationRequested();
                        if (File.Exists(p)) {
                            string rpath = JoinRemote(destDir, Path.GetFileName(p));
                            if (!checkRemoteOverwrite(rpath, new FileInfo(p).Length)) continue;
                            UploadFileCore(p, rpath, mode, ct);
                        } else if (Directory.Exists(p)) {
                            string rootName = Path.GetFileName(p.TrimEnd('\\', '/'));
                            string targetDir = JoinRemote(destDir, rootName);
                            CreateRemoteDir(targetDir, mode);
                            foreach (string sub in Directory.GetDirectories(p, "*", SearchOption.AllDirectories)) {
                                ct.ThrowIfCancellationRequested();
                                if (Directory.GetFiles(sub).Length == 0 && Directory.GetDirectories(sub).Length == 0) {
                                    string relSub = sub.Substring(p.Length).TrimStart('\\', '/').Replace('\\', '/');
                                    CreateRemoteDir(JoinRemote(targetDir, relSub), mode);
                                }
                            }
                            var small = new List<string>();
                            var large = new List<string>();
                            long smallTotalBytes = 0;
                            foreach (string f in Directory.GetFiles(p, "*", SearchOption.AllDirectories)) {
                                ct.ThrowIfCancellationRequested();
                                string rel = f.Substring(p.Length).TrimStart('\\', '/');
                                string rpath = JoinRemote(targetDir, rel.Replace('\\', '/'));
                                long fsz = new FileInfo(f).Length;
                                if (!checkRemoteOverwrite(rpath, fsz)) continue;
                                if (fsz < 8L * 1024 * 1024 && mode != TransferMode.UsbOnly && !string.IsNullOrEmpty(_netBaseUrl)) {
                                    small.Add(rel);
                                    smallTotalBytes += fsz + 1024;
                                } else {
                                    large.Add(rel);
                                }
                            }
                            if (small.Count > 0) {
                                var sw = Stopwatch.StartNew();
                                long tarDone = 0, lastUi = 0;
                                string tarTitle = T("Streaming " + small.Count + " small files (" + rootName + ")...",
                                                    "Invio " + small.Count + " file piccoli (" + rootName + ")...");
                                UpdateProgressUi(tarTitle, 0, 0, Math.Max(smallTotalBytes, 1), sw, false);
                                Log(tarTitle);
                                NetHttp.UploadTar(_netBaseUrl, targetDir, p, small, n => {
                                    long d = Interlocked.Add(ref tarDone, n);
                                    long ms = sw.ElapsedMilliseconds;
                                    if (ms - Interlocked.Read(ref lastUi) >= 100) {
                                        Interlocked.Exchange(ref lastUi, ms);
                                        UpdateProgressUi(tarTitle, d, 0, Math.Max(smallTotalBytes, d), sw, false);
                                    }
                                }, ct);
                                UpdateProgressUi(T("Done: ", "Completato: ") + rootName, tarDone, 0, Math.Max(tarDone, 1), sw, false);
                                Log(string.Format(T("Extracted {0} small files in {1:F2}s", "Estratti {0} file piccoli in {1:F2}s"), small.Count, sw.Elapsed.TotalSeconds));
                            }
                            foreach (string rel in large) {
                                ct.ThrowIfCancellationRequested();
                                UploadFileCore(Path.Combine(p, rel), JoinRemote(targetDir, rel.Replace('\\', '/')), mode, ct);
                            }
                        }
                    }
                }, ct);
            } catch (OperationCanceledException) {
                Log(T("Transfer cancelled.", "Trasferimento annullato."));
            } catch (Exception ex) {
                string msg = (ex is AggregateException && ex.InnerException != null) ? ex.InnerException.Message : ex.Message;
                Log(T("ERROR: ", "ERRORE: ") + msg);
                MessageBox.Show(T("Transfer error:\n", "Errore trasferimento:\n") + msg, "Kai-MTP PC", MessageBoxButtons.OK, MessageBoxIcon.Error);
            } finally {
                SetBusy(false);
            }
            await RefreshDirAsync();
        }

        async Task PickUploadFilesAsync() {
            using (var dlg = new OpenFileDialog { Multiselect = true, Title = T("Select files to upload to Switch 2", "Seleziona file da inviare su Switch 2") }) {
                if (dlg.ShowDialog() == DialogResult.OK) await UploadPathsAsync(dlg.FileNames);
            }
        }

        async Task PickUploadFolderAsync() {
            using (var dlg = new FolderBrowserDialog { Description = T("Select folder to upload to Switch 2", "Seleziona cartella da inviare su Switch 2") }) {
                if (dlg.ShowDialog() == DialogResult.OK) await UploadPathsAsync(new[] { dlg.SelectedPath });
            }
        }

        async Task DownloadSelectedAsync() {
            var items = GetSelectedEntries();
            if (_busy || items.Count == 0) return;

            using (var dlg = new FolderBrowserDialog { Description = T("Choose destination folder on PC", "Scegli dove salvare i file sul PC") }) {
                if (dlg.ShowDialog() != DialogResult.OK) return;
                SetBusy(true);
                _cts = new CancellationTokenSource();
                var ct = _cts.Token;
                var mode = _mode;
                string dir = _curDir;
                try {
                    await Task.Run(() => {
                        bool overwriteAll = false;
                        Action<string, string, long> downloadOne = (rpath, localOut, fsize) => {
                            ct.ThrowIfCancellationRequested();
                            string parent = Path.GetDirectoryName(localOut);
                            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                            if (!overwriteAll && File.Exists(localOut)) {
                                var act = AskOverwrite(localOut, new FileInfo(localOut).Length, fsize);
                                if (act == OverwriteAction.Cancel) throw new OperationCanceledException();
                                if (act == OverwriteAction.Skip) {
                                    Log(T("Skipped existing file: ", "File esistente saltato: ") + Path.GetFileName(localOut));
                                    return;
                                }
                                if (act == OverwriteAction.OverwriteAll) overwriteAll = true;
                            }
                            DownloadFileCore(rpath, localOut, mode, ct);
                        };
                        Action<string, string> downloadDir = null;
                        downloadDir = (rdir, ldir) => {
                            ct.ThrowIfCancellationRequested();
                            Directory.CreateDirectory(ldir);
                            foreach (var ent in ListRemoteEntries(rdir, mode)) {
                                string rchild = JoinRemote(rdir, ent.Name);
                                string lchild = Path.Combine(ldir, ent.Name);
                                if (ent.IsDir) downloadDir(rchild, lchild);
                                else downloadOne(rchild, lchild, ent.Size);
                            }
                        };

                        foreach (var item in items) {
                            string rpath = JoinRemote(dir, item.Name);
                            string lpath = Path.Combine(dlg.SelectedPath, item.Name);
                            if (item.IsDir) downloadDir(rpath, lpath);
                            else downloadOne(rpath, lpath, item.Size);
                        }
                    }, ct);
                } catch (OperationCanceledException) {
                    Log(T("Download cancelled.", "Download annullato."));
                } catch (Exception ex) {
                    string msg = (ex is AggregateException && ex.InnerException != null) ? ex.InnerException.Message : ex.Message;
                    Log(T("Download error: ", "Errore download: ") + msg);
                    MessageBox.Show(T("Download error:\n", "Errore download:\n") + msg, "Kai-MTP PC", MessageBoxButtons.OK, MessageBoxIcon.Error);
                } finally {
                    SetBusy(false);
                }
            }
        }

        async Task RunBenchmarkAsync() {
            if (_busy) return;
            SetBusy(true);
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            var mode = _mode;
            string tmpUp = Path.GetTempFileName(), tmpDn = Path.GetTempFileName();
            string remote = "/.kaimtp_bench.tmp";
            try {
                int benchMiB = (_lastInfo != null && _lastInfo.UsbMps >= 1024) ? 256 : 64;
                Log(T("=== Starting " + benchMiB + " MiB Benchmark (", "=== Avvio Benchmark " + benchMiB + " MiB (") + ModeLabel(mode) + ") ===");
                string shaUp = "";
                await Task.Run(() => {
                    byte[] block = new byte[1024 * 1024];
                    new Random(42).NextBytes(block);
                    using (var fs = File.Create(tmpUp))
                        for (int i = 0; i < benchMiB; i++) fs.Write(block, 0, block.Length);
                    using (var sha = SHA256.Create())
                    using (var fs = File.OpenRead(tmpUp))
                        shaUp = BitConverter.ToString(sha.ComputeHash(fs));

                    UploadFileCore(tmpUp, remote, mode, ct);
                    DownloadFileCore(remote, tmpDn, mode, ct);

                    string shaDn;
                    using (var sha = SHA256.Create())
                    using (var fs = File.OpenRead(tmpDn))
                        shaDn = BitConverter.ToString(sha.ComputeHash(fs));
                    if (shaUp != shaDn) throw new IOException("SHA-256 mismatch!");
                    Log(T("Benchmark complete: SHA-256 verified OK!", "Benchmark completato: SHA-256 verificato OK!"));
                }, ct);
            } catch (OperationCanceledException) {
                Log(T("Benchmark cancelled.", "Benchmark annullato."));
            } catch (Exception ex) {
                string msg = (ex is AggregateException && ex.InnerException != null) ? ex.InnerException.Message : ex.Message;
                Log(T("Benchmark failed: ", "Benchmark fallito: ") + msg);
            } finally {
                bool deleted = false;
                if (!string.IsNullOrEmpty(_netBaseUrl)) {
                    try { NetHttp.RequestJson(_netBaseUrl + "/api/delete?path=" + Uri.EscapeDataString(remote), "DELETE"); deleted = true; } catch {}
                }
                if (!deleted && _usb.IsConnected) {
                    try { _usb.Delete(remote); } catch {}
                }
                try { File.Delete(tmpUp); } catch {}
                try { File.Delete(tmpDn); } catch {}
                SetBusy(false);
            }
        }

        void OnDragEnter(object sender, DragEventArgs e) {
            e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        }

        async void OnDragDrop(object sender, DragEventArgs e) {
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files != null && files.Length > 0) await UploadPathsAsync(files);
        }

        static string Prompt(string title, string label) {
            using (var f = new Form { AutoScaleMode = AutoScaleMode.None, Text = title, Width = 360, Height = 150, StartPosition = FormStartPosition.CenterParent, BackColor = C_CARD, ForeColor = C_TEXT, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false }) {
                var l = new Label { Text = label, Left = 16, Top = 14, AutoSize = true, ForeColor = C_DIM };
                var tb = new TextBox { Left = 16, Top = 38, Width = 310, BackColor = C_BG, ForeColor = C_TEXT, BorderStyle = BorderStyle.FixedSingle };
                var ok = new Button { Text = "OK", Left = 246, Top = 74, Width = 80, DialogResult = DialogResult.OK, BackColor = C_CYAN, ForeColor = Color.Black, FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI Semibold", 9.2f) };
                ok.FlatAppearance.BorderSize = 0;
                f.Controls.AddRange(new Control[] { l, tb, ok });
                f.AcceptButton = ok;
                return f.ShowDialog() == DialogResult.OK ? tb.Text : null;
            }
        }

        [STAThread]
        static void Main() {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }
    }
}
