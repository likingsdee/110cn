using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using static Native;

// Match the server's completed combat-objective claim policy. Native active and
// completion checks precede this local scene check; C34 still validates the run,
// durable objective evidence and atomic rewards. NPC fields remain unchanged.
internal static class QuestDungeonCompletionCompatibility
{
    internal const int Site = 0x3177CC4;
    internal const string Original = "E807428D00";
    internal static readonly (int Rva, string Original, string Code, byte Branch)[] Entries =
    [
        (Site, Original, QuestDungeonCompletionStub.Code, 0xE8),
        (0x3027723, "E8A847A200", QuestDungeonCompletionStub.DialogCode, 0xE8),
        (0x30279AD, "E81E45A200", QuestDungeonCompletionStub.ManualCode, 0xE8),
        (0x33AC1FC, "664183F8087521", QuestDungeonCompletionStub.FeedbackCode, 0xE9)
    ];
    internal static readonly (int Rva, string Bytes)[] Signatures =
    [
        (Site, Original + "83F8037520"),
        (0x3177C21, "E8BA041500488BF04885C0"), // resource returned into RSI
        (0x3177CE2, "83F80A7407B9619C0000EB6F"), // native dungeon rejection
        (0x30276FA, "410FB6F0488BDA4885D2"), // dialog resource in RBX
        (0x3027723, "E8A847A200BF0305000083F8037568"),
        (0x302779F, "488BC8E82947A20083F80B"), // later scene checks stay native
        (0x3027956, "BB619C00008BCBE87E123502"), // text40033 loaded into EBX
        (0x302798E, "48897810488BEA"), // manual resource in RBP
        (0x30279AD, "E81E45A20083F8030F8582000000"),
        (0x3027A08, "4C8BC5BAF0020000"), // native completion dialog2F0
        (0x3027BE0, "BB619C00008BCBE8F40F3502"),
        (0x33AC1FC, "664183F8087521B9B3AD0000E8D3C9FC01"), // ACK34 silent tail and error8 text
        (0x33AC20D, "BA030500004C8BC04533C9488B0DC9ADE806E8ACDD5C01"), // native modal503
        (0x3A4BED0, "40534883EC20488BD9488B0D10AD7E064885C9741E"),
        (0x597F266, "41C7878004000003000000"), // clear-map kind 3
        (0x597F1C6, "41C7878004000006000000"), // hunt-enemy kind 6
        (0x597D496, "418987B0040000"), // native subtype
        (0x597C7FE, "4189B798050000"), // item reward 0 (ESI=0)
        (0x596951B, "4489A39C020000"), // absent job-change type is 0
        (0x5981E87, "4183BFAC020000FF750E418B87A8020000418987AC020000")
    ];

    internal static void Validate(Func<int, int, byte[]?> read)
    {
        foreach (var signature in Signatures)
        {
            byte[] expected = Convert.FromHexString(signature.Bytes);
            if (read(signature.Rva, expected.Length)?.AsSpan().SequenceEqual(expected) != true)
                throw new InvalidDataException("副本任务领取入口版本不匹配。");
        }
    }

    internal static bool HasActiveFrame(long imageBase, long ip, ReadOnlySpan<byte> stack)
    {
        bool Inside(long value) =>
            (value >= imageBase + 0x3177BD0 && value < imageBase + 0x3177DCE) ||
            (value >= imageBase + 0x30276F0 && value < imageBase + 0x302796D) ||
            (value >= imageBase + 0x3027970 && value < imageBase + 0x3027CCF) ||
            (value >= imageBase + 0x33AA100 && value < imageBase + 0x33AC27F);
        if (Inside(ip)) return true;
        for (int offset = 0; offset + 8 <= stack.Length; offset += 8)
            if (Inside(BinaryPrimitives.ReadInt64LittleEndian(stack[offset..]))) return true;
        return false;
    }

    internal static void ApplyCalls(long imageBase, long block, Action<long, byte[]> write,
        Func<long, int, byte[]?> read, out bool rollbackVerified)
    {
        rollbackVerified = true;
        int attempted = 0;
        try
        {
            for (int index = 0; index < Entries.Length; index++)
            {
                long site = imageBase + Entries[index].Rva;
                byte[] patch = Enumerable.Repeat((byte)0x90,Entries[index].Original.Length/2).ToArray();
                patch[0]=Entries[index].Branch;
                BitConverter.GetBytes(checked((int)(block + index * 0x200 - site - 5))).CopyTo(patch,1);
                attempted = index + 1;
                write(site, patch);
                if (read(site, patch.Length)?.AsSpan().SequenceEqual(patch) != true)
                    throw new IOException("副本任务领取入口复验失败。");
            }
        }
        catch (Exception failure)
        {
            var failures = new List<Exception> { failure };
            for (int index = attempted - 1; index >= 0; index--)
            {
                try
                {
                    long site = imageBase + Entries[index].Rva;
                    byte[] original = Convert.FromHexString(Entries[index].Original);
                    write(site, original);
                    if (read(site, original.Length)?.AsSpan().SequenceEqual(original) != true)
                        throw new IOException("副本任务领取入口回滚复验失败。");
                }
                catch (Exception rollbackFailure) { rollbackVerified = false; failures.Add(rollbackFailure); }
            }
            if (!rollbackVerified) throw new AggregateException(failures);
            throw;
        }
    }
}

internal static partial class Program
{
    static void TryPatchQuestDungeonCompletion(Target target)
    {
        if (!QuestDungeonCompletionCompatibility.Signatures.All(signature =>
            Read(target.Handle, target.Base + signature.Rva, signature.Bytes.Length / 2)
                ?.SequenceEqual(Convert.FromHexString(signature.Bytes)) == true)) return;
        Suspend(target);
        long block = 0;
        bool installed = false, safeToFree = true, resume = true;
        try
        {
            QuestDungeonCompletionCompatibility.Validate((rva, size) => Read(target.Handle, target.Base + rva, size));
            if (!IsQuestCompletionIdle(target)) return;
            byte[] code = new byte[QuestDungeonCompletionCompatibility.Entries.Length * 0x200];
            for (int index = 0; index < QuestDungeonCompletionCompatibility.Entries.Length; index++)
                Bind(Convert.FromHexString(QuestDungeonCompletionCompatibility.Entries[index].Code),
                    0x1111111111111111, target.Base).CopyTo(code, index * 0x200);
            for (long near = target.Base + 0x1B000000; near < target.Base + 0x70000000; near += 0x10000)
            {
                block = VirtualAllocEx(target.Handle, (nint)near, (nuint)code.Length, 0x3000, 0x04).ToInt64();
                if (block != 0) break;
            }
            if (block == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "Allocate quest completion entry");
            Write(target.Handle, block, code);
            Protect(target.Handle, block, code.Length, 0x20);
            if (!FlushInstructionCache(target.Handle, (nint)block, (nuint)code.Length) ||
                Read(target.Handle, block, code.Length)?.SequenceEqual(code) != true)
                throw new IOException("副本任务领取代码复验失败。");
            bool rollbackVerified = true;
            try
            {
                QuestDungeonCompletionCompatibility.ApplyCalls(target.Base, block,
                    (site, patch) => WriteCode(target.Handle, site, patch),
                    (site, size) => Read(target.Handle, site, size), out rollbackVerified);
            }
            catch (Exception originalFailure)
            {
                if (!rollbackVerified)
                {
                    safeToFree = false;
                    resume = false;
                    if (!TerminateProcess(target.Handle, 1))
                        throw new AggregateException(originalFailure, new Win32Exception(Marshal.GetLastWin32Error()));
                }
                throw;
            }
            installed = target.QuestDungeonCompletion = true;
            Log("QUEST_DUNGEON_COMPLETION_ENTRY: sites=3; feedback=ACK34/7,32513; native checks and C34 validation retained");
        }
        finally
        {
            if (!installed && safeToFree && block != 0) VirtualFreeEx(target.Handle, (nint)block, 0, 0x8000);
            if (resume) Resume(target);
        }
    }

    static bool IsQuestCompletionIdle(Target target)
    {
        foreach (ProcessThread thread in target.Process.Threads)
        {
            using (thread)
            {
                IntPtr handle = OpenThread(0x48, false, checked((uint)thread.Id));
                if (handle == IntPtr.Zero)
                {
                    int error=Marshal.GetLastWin32Error();
                    if(error==87)return false;
                    throw new Win32Exception(error);
                }
                IntPtr allocation = Marshal.AllocHGlobal(0x4E0);
                try
                {
                    bool active=OwnedThreadInspection.HasActiveFrame(
                        () => ReadOwnedThreadExitCode(handle,thread.Id), () => {
                    if (GetProcessIdOfThread(handle) != target.Process.Id)
                        throw new InvalidDataException("任务线程不属于当前客户端。");
                    IntPtr context = (IntPtr)((allocation.ToInt64() + 15) & ~15L);
                    Marshal.Copy(new byte[0x4D0], 0, context, 0x4D0);
                    Marshal.WriteInt32(context, 0x30, 0x100001);
                    if (!GetThreadContext(handle, context)) throw new Win32Exception(Marshal.GetLastWin32Error());
                    long ip = Marshal.ReadInt64(context, 0xF8), sp = Marshal.ReadInt64(context, 0x98);
                    byte[] basic = new byte[48];
                    if (NtQueryInformationThread(handle, 0, basic, basic.Length, out int returned) != 0 || returned != basic.Length)
                        throw new InvalidDataException("无法核对任务线程栈边界。");
                    long teb = BitConverter.ToInt64(basic, 8);
                    byte[] bounds = Read(target.Handle, checked(teb + 8), 16)
                        ?? throw new InvalidDataException("无法读取任务线程栈边界。");
                    long top = BitConverter.ToInt64(bounds), bottom = BitConverter.ToInt64(bounds, 8);
                    int stackBytes=OwnedThreadInspection.StackByteCount(bottom,top,sp);
                    byte[] stack = Read(target.Handle, sp, stackBytes)
                        ?? throw new InvalidDataException("无法核对活动任务调用。");
                    return QuestDungeonCompletionCompatibility.HasActiveFrame(target.Base, ip, stack);
                    },error=>ReportDeferredThreadSnapshot(target,thread.Id,error));
                    if(active)return false;
                }
                finally { Marshal.FreeHGlobal(allocation); CloseHandle(handle); }
            }
        }
        return true;
    }
}
