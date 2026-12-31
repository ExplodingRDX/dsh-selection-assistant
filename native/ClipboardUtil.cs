// Clipboard snapshot / restore helpers built on raw Win32 calls. Everything here must run on an STA thread.
//
// WPF's Clipboard goes through OLE, and OleGetClipboard / OleSetClipboard retry for a second or more per
// call while another process holds the clipboard. A few gestures in a row stacked those waits, so the
// toolbar showed up seconds after the selection and the restore usually failed. These helpers open the
// clipboard with a short, bounded wait instead: a capture either finishes quickly or is skipped.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace SelectionHelper
{
    /// <summary>One clipboard format, copied so it can be written back after the capture.</summary>
    internal sealed class ClipboardEntry
    {
        public uint Format;
        /// <summary>Raw bytes of a global-memory format; null for handle formats.</summary>
        public byte[] Bytes;
        /// <summary>Owned copy of a GDI handle (CF_BITMAP / CF_PALETTE / CF_ENHMETAFILE); IntPtr.Zero otherwise.</summary>
        public IntPtr Handle;
    }

    internal sealed class ClipboardSnapshot
    {
        public readonly List<ClipboardEntry> Entries = new List<ClipboardEntry>();

        /// <summary>Frees the handle copies that were never handed to the clipboard.</summary>
        public void Release()
        {
            foreach (ClipboardEntry entry in Entries)
            {
                if (entry.Handle == IntPtr.Zero) continue;
                ClipboardUtil.DeleteHandle(entry.Format, entry.Handle);
                entry.Handle = IntPtr.Zero;
            }
            Entries.Clear();
        }
    }

    internal static class ClipboardUtil
    {
        /// <summary>How long to wait for another process to release the clipboard (8 x 25 ms).</summary>
        private const int OpenAttempts = 8;
        private const int OpenRetryMs = 25;
        /// <summary>How many times a restore re-opens the clipboard before giving up.</summary>
        private const int RestoreAttempts = 6;
        private const int RestoreRetryMs = 30;
        private const int MaxFormats = 64;
        private const long MaxFormatBytes = 64L * 1024 * 1024;
        private const long MaxTotalBytes = 128L * 1024 * 1024;

        /// <summary>Opens the clipboard, waiting a bounded time for another process to release it.</summary>
        public static bool TryOpenClipboard()
        {
            for (int attempt = 0; attempt < OpenAttempts; attempt++)
            {
                if (Native.OpenClipboard(IntPtr.Zero)) return true;
                Thread.Sleep(OpenRetryMs);
            }
            return false;
        }

        /// <summary>
        /// Copies every clipboard format. Returns false (with a reason) when the clipboard cannot be opened
        /// in time or holds something that cannot be copied, so the caller can skip the capture instead of
        /// losing the user's clipboard content.
        /// </summary>
        public static bool Backup(out ClipboardSnapshot snapshot, out string reason)
        {
            snapshot = null;
            reason = null;
            if (!TryOpenClipboard())
            {
                reason = "clipboard is locked by another application; skipping capture";
                return false;
            }
            try
            {
                var result = new ClipboardSnapshot();
                long total = 0;
                uint format = 0;
                while ((format = Native.EnumClipboardFormats(format)) != 0)
                {
                    if (result.Entries.Count >= MaxFormats)
                    {
                        result.Release();
                        reason = "clipboard holds more than " + MaxFormats + " formats; skipping capture to avoid losing clipboard content";
                        return false;
                    }
                    // A METAFILEPICT block owns an HMETAFILE that the clipboard frees on EmptyClipboard, so a
                    // byte copy would dangle. It is rare enough to give up on.
                    if (format == Native.CF_METAFILEPICT)
                    {
                        result.Release();
                        reason = "clipboard holds CF_METAFILEPICT, which cannot be backed up; skipping capture to avoid losing it";
                        return false;
                    }
                    IntPtr handle = Native.GetClipboardData(format);
                    if (handle == IntPtr.Zero)
                    {
                        result.Release();
                        reason = "clipboard format " + DescribeFormat(format) + " could not be read; skipping capture to avoid losing clipboard content";
                        return false;
                    }
                    if (IsHandleFormat(format))
                    {
                        IntPtr copy = CopyHandle(format, handle);
                        if (copy == IntPtr.Zero)
                        {
                            result.Release();
                            reason = "clipboard format " + DescribeFormat(format) + " could not be copied; skipping capture to avoid losing clipboard content";
                            return false;
                        }
                        result.Entries.Add(new ClipboardEntry { Format = format, Handle = copy });
                        continue;
                    }
                    IntPtr pointer = Native.GlobalLock(handle);
                    if (pointer == IntPtr.Zero)
                    {
                        result.Release();
                        reason = "clipboard format " + DescribeFormat(format) + " is not global memory; skipping capture to avoid losing clipboard content";
                        return false;
                    }
                    try
                    {
                        long size = (long)Native.GlobalSize(handle).ToUInt64();
                        if (size > MaxFormatBytes || total + size > MaxTotalBytes)
                        {
                            result.Release();
                            reason = "clipboard format " + DescribeFormat(format) + " is too large to back up (" + size + " bytes); skipping capture";
                            return false;
                        }
                        var bytes = new byte[size];
                        if (size > 0) Marshal.Copy(pointer, bytes, 0, (int)size);
                        result.Entries.Add(new ClipboardEntry { Format = format, Bytes = bytes });
                        total += size;
                    }
                    finally { Native.GlobalUnlock(handle); }
                }
                snapshot = result;
                return true;
            }
            finally { Native.CloseClipboard(); }
        }

        /// <summary>
        /// Writes the snapshot back. The global blocks are prepared before the clipboard is emptied, so a
        /// retry never hands the clipboard a block twice. Returns false (with an error) when the clipboard
        /// stays locked; the caller's captured text then stays on the clipboard.
        /// </summary>
        public static bool Restore(ClipboardSnapshot snapshot, out string error)
        {
            error = null;
            if (snapshot == null) return true;
            for (int attempt = 0; attempt < RestoreAttempts; attempt++)
            {
                if (attempt > 0) Thread.Sleep(RestoreRetryMs);
                var blocks = new List<KeyValuePair<uint, IntPtr>>();
                if (!PrepareBlocks(snapshot, blocks, out error))
                {
                    FreeBlocks(blocks);
                    return false;
                }
                if (!TryOpenClipboard())
                {
                    error = "clipboard is locked by another application";
                    FreeBlocks(blocks);
                    continue;
                }
                try
                {
                    if (!Native.EmptyClipboard())
                    {
                        error = "EmptyClipboard failed (error " + Marshal.GetLastWin32Error() + ")";
                        FreeBlocks(blocks);
                        continue;
                    }
                    int index = 0;
                    while (index < blocks.Count && Native.SetClipboardData(blocks[index].Key, blocks[index].Value) != IntPtr.Zero) index++;
                    if (index < blocks.Count)
                    {
                        // Everything before `index` now belongs to the clipboard; the rest is still ours.
                        error = "SetClipboardData failed for " + DescribeFormat(blocks[index].Key);
                        for (int rest = index; rest < blocks.Count; rest++) Native.GlobalFree(blocks[rest].Value);
                        return false;
                    }
                    foreach (ClipboardEntry entry in snapshot.Entries)
                    {
                        if (entry.Handle == IntPtr.Zero) continue;
                        if (Native.SetClipboardData(entry.Format, entry.Handle) != IntPtr.Zero)
                        {
                            entry.Handle = IntPtr.Zero; // owned by the clipboard now
                            continue;
                        }
                        error = "SetClipboardData failed for " + DescribeFormat(entry.Format);
                        snapshot.Release(); // frees the handle copies the clipboard never took
                        return false;
                    }
                    return true;
                }
                finally { Native.CloseClipboard(); }
            }
            return false;
        }

        /// <summary>Current clipboard text, or null when the clipboard is locked or holds no text.</summary>
        public static string TryGetText()
        {
            if (!TryOpenClipboard()) return null;
            try
            {
                IntPtr handle = Native.GetClipboardData(Native.CF_UNICODETEXT);
                if (handle == IntPtr.Zero) return null;
                IntPtr pointer = Native.GlobalLock(handle);
                if (pointer == IntPtr.Zero) return null;
                try { return Marshal.PtrToStringUni(pointer); }
                finally { Native.GlobalUnlock(handle); }
            }
            catch { return null; }
            finally { Native.CloseClipboard(); }
        }

        internal static void DeleteHandle(uint format, IntPtr handle)
        {
            try
            {
                if (format == Native.CF_ENHMETAFILE) Native.DeleteEnhMetaFile(handle);
                else Native.DeleteObject(handle);
            }
            catch { }
        }

        private static bool PrepareBlocks(ClipboardSnapshot snapshot, List<KeyValuePair<uint, IntPtr>> blocks, out string error)
        {
            error = null;
            try
            {
                foreach (ClipboardEntry entry in snapshot.Entries)
                {
                    if (entry.Bytes == null) continue;
                    IntPtr memory = Native.GlobalAlloc(Native.GMEM_MOVEABLE, (UIntPtr)entry.Bytes.Length);
                    if (memory == IntPtr.Zero)
                    {
                        error = "GlobalAlloc failed for " + DescribeFormat(entry.Format);
                        return false;
                    }
                    IntPtr pointer = Native.GlobalLock(memory);
                    if (pointer == IntPtr.Zero)
                    {
                        Native.GlobalFree(memory);
                        error = "GlobalLock failed for " + DescribeFormat(entry.Format);
                        return false;
                    }
                    try
                    {
                        if (entry.Bytes.Length > 0) Marshal.Copy(entry.Bytes, 0, pointer, entry.Bytes.Length);
                    }
                    finally { Native.GlobalUnlock(memory); }
                    blocks.Add(new KeyValuePair<uint, IntPtr>(entry.Format, memory));
                }
                return true;
            }
            catch (Exception failure)
            {
                error = failure.Message;
                return false;
            }
        }

        private static void FreeBlocks(List<KeyValuePair<uint, IntPtr>> blocks)
        {
            foreach (KeyValuePair<uint, IntPtr> block in blocks)
            {
                try { Native.GlobalFree(block.Value); }
                catch { }
            }
            blocks.Clear();
        }

        private static bool IsHandleFormat(uint format)
        {
            return format == Native.CF_BITMAP || format == Native.CF_PALETTE || format == Native.CF_ENHMETAFILE;
        }

        private static IntPtr CopyHandle(uint format, IntPtr handle)
        {
            if (format == Native.CF_BITMAP) return Native.CopyImage(handle, Native.IMAGE_BITMAP, 0, 0, Native.LR_COPYRETURNORG);
            if (format == Native.CF_PALETTE) return Native.CopyPalette(handle);
            if (format == Native.CF_ENHMETAFILE) return Native.CopyEnhMetaFileW(handle, null);
            return IntPtr.Zero;
        }

        private static string DescribeFormat(uint format)
        {
            switch (format)
            {
                case Native.CF_TEXT: return "CF_TEXT";
                case Native.CF_BITMAP: return "CF_BITMAP";
                case Native.CF_METAFILEPICT: return "CF_METAFILEPICT";
                case Native.CF_OEMTEXT: return "CF_OEMTEXT";
                case Native.CF_PALETTE: return "CF_PALETTE";
                case Native.CF_UNICODETEXT: return "CF_UNICODETEXT";
                case Native.CF_ENHMETAFILE: return "CF_ENHMETAFILE";
            }
            var name = new StringBuilder(128);
            int length = Native.GetClipboardFormatNameW(format, name, name.Capacity);
            return length > 0 ? name.ToString() : "format " + format;
        }
    }
}
