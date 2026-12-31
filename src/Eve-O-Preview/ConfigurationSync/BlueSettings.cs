using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace EveOPreview.ConfigurationSync;

// Non-executing reader for both Blue stream versions used by EVE personal settings.
// Keep all primitive payloads (including opaque classes) byte-for-byte. A reference
// can cross a section boundary, so raw byte slicing or copying original slot numbers
// between two files is unsafe. Rebuild the reference table for each output graph.
internal sealed class BlueSettings
{
    public const int Limit = 16 * 1024 * 1024;
    private sealed class Node(int tag)
    {
        internal readonly int Tag = tag;
        internal byte[] Payload = [];
        internal List<Node> Items = [];
        internal bool Shared;
        internal bool Is(string key) => Tag is 13 or 19 or 46 && Payload.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(key));
        internal int Index(string key)
        {
            if (Tag != 22) throw Invalid();
            for (int i = 1; i < Items.Count; i += 2)
                if (Items[i].Is(key)) return i - 1;
            return -1;
        }
        internal Node Find(string key) => Index(key) is var i && i >= 0 ? Items[i] : null;
        internal Node Value => Tag is 44 or 20 && Items.Count == 2 && Items[0].Tag is 47 or 3 ? Items[1] : throw Invalid();
        internal Node Copy() => new(Tag) { Payload = Payload, Items = [.. Items] };
    }

    private static InvalidDataException Invalid() => new("不支持的 EVE 配置格式或文件不完整，未写入。");
    private readonly Node root;
    private readonly bool inlineSlots;
    private readonly BinaryReader input;
    private readonly int end;
    private readonly int[] slots;
    private readonly Dictionary<int, Node> references = [];
    private int cursor, nodes;

    public BlueSettings(byte[] raw)
    {
        if (raw.Length is < 4 or > Limit) throw Invalid();
        using var stream = new MemoryStream(raw, false);
        input = new BinaryReader(stream);
        if (raw[0] == 125 && raw[1] == 1)
        {
            inlineSlots = true;
            stream.Position = 2;
            end = raw.Length;
            root = Read(0);
            if (root.Tag != 22 || stream.Position != end) throw Invalid();
            return;
        }
        if (raw[0] != 126 || raw.Length < 6) throw Invalid();
        input.ReadByte();
        int n = input.ReadInt32();
        if (n < 0 || n > 200000 || 4 * n > raw.Length - 6) throw Invalid();
        slots = new int[n];
        stream.Position = end = raw.Length - 4 * n;
        for (int i = 0; i < n; i++) slots[i] = input.ReadInt32();
        stream.Position = 5;
        root = Read(0);
        if (root.Tag != 22 || stream.Position != end || cursor != n) throw Invalid();
    }

    private int Size()
    {
        int n = input.ReadByte();
        if (n == 255) n = input.ReadInt32();
        return n < 0 || n > Limit ? throw Invalid() : n;
    }

    private Node Read(int depth)
    {
        if (input.BaseStream.Position >= end || depth > 128 || ++nodes > 500000) throw Invalid();
        byte tag = input.ReadByte();
        if (tag >= 128) throw Invalid();
        if (tag == 27) return references.TryGetValue(Size() + (inlineSlots ? 1 : 0), out var v) ? v : throw Invalid();
        var node = new Node(tag & 63) { Shared = (tag & 64) != 0 };
        int slot = 0;
        if (node.Shared && inlineSlots) slot = ++cursor;
        else if (node.Shared)
        {
            if (cursor >= slots.Length) throw Invalid();
            slot = slots[cursor++];
            if (slot < 1 || slot > slots.Length) throw Invalid();
        }
        int bytes = 0, children = 0;
        switch (node.Tag)
        {
            case 1 or 7 or 8 or 9 or 11 or 14 or 31 or 32 or 36 or 38 or 40: break;
            case 3 or 10: bytes = 8; break;
            case 4: bytes = 4; break;
            case 5 or 41: bytes = 2; break;
            case 6 or 15 or 17: bytes = 1; break;
            case 16: bytes = input.ReadByte(); break;
            case 2 or 13 or 19 or 46 or 47: bytes = Size(); break;
            case 18: bytes = Size() * 2; break;
            case 20 or 21: children = Size(); break;
            case 22: children = Size() * 2; break;
            case 23 or 44: children = 2; break;
            case 37 or 39: children = 1; break;
            case 34 or 35:
                node.Items.Add(Read(depth + 1));
                for (int j = 0; j < 2; j++)
                {
                    while (input.ReadByte() != 45)
                    {
                        input.BaseStream.Position--;
                        node.Items.Add(Read(depth + 1));
                    }
                    node.Items.Add(new Node(45));
                }
                break;
            default: throw Invalid();
        }
        if (bytes > end - input.BaseStream.Position || children > end - input.BaseStream.Position) throw Invalid();
        if (bytes != 0) node.Payload = input.ReadBytes(bytes);
        for (int i = 0; i < children; i++) node.Items.Add(Read(depth + 1));
        if (node.Shared && !references.TryAdd(slot, node)) throw Invalid();
        return node;
    }

    public byte[] Encode()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        var ids = new Dictionary<Node, int>();
        void Count(int n)
        {
            writer.Write((byte)Math.Min(n, 255));
            if (n >= 255) writer.Write(n);
        }
        void Write(Node node, int depth)
        {
            if (depth > 128 || stream.Length > Limit) throw Invalid();
            if (node.Shared && !ids.TryAdd(node, ids.Count + 1))
            {
                writer.Write((byte)27);
                Count(ids[node] - (inlineSlots ? 1 : 0));
                return;
            }
            writer.Write((byte)(node.Tag | (node.Shared ? 64 : 0)));
            switch (node.Tag)
            {
                case 20 or 21: Count(node.Items.Count); break;
                case 22: Count(node.Items.Count / 2); break;
                case 16: writer.Write((byte)node.Payload.Length); break;
                case 18: Count(node.Payload.Length / 2); break;
                case 2 or 13 or 19 or 46 or 47: Count(node.Payload.Length); break;
            }
            writer.Write(node.Payload);
            foreach (var item in node.Items) Write(item, depth + 1);
        }
        if (inlineSlots)
        {
            writer.Write((byte)125);
            writer.Write((byte)1);
            Write(root, 0);
            return stream.ToArray();
        }
        writer.Write((byte)126);
        writer.Write(0);
        Write(root, 0);
        for (int i = 1; i <= ids.Count; i++) writer.Write(i);
        stream.Position = 1;
        writer.Write(ids.Count);
        return stream.ToArray();
    }

    // Dictionaries store the value before its key. Copy on the path to a
    // mutation to leave other uses of a shared dictionary untouched.
    private static void Set(Node dest, string key, Node value, Node source = null)
    {
        int i = dest.Index(key);
        if (i >= 0)
        {
            if (value == null) dest.Items.RemoveRange(i, 2);
            else dest.Items[i] = value;
        }
        else if (value != null)
        {
            dest.Items.Add(value);
            dest.Items.Add(source?.Items[source.Index(key) + 1] ?? new Node(19) { Payload = Encoding.UTF8.GetBytes(key) });
        }
    }

    private static Node Stamped(Node value, long time) => new(44)
    {
        Items = [new Node(47) { Payload = BitConverter.GetBytes(time) }, value]
    };

    private static bool OverviewHeader(Node key) =>
        key.Tag is 20 or 37 or 44 && key.Items.Count > 0 && key.Items[0].Is("overviewScroll2");

    private static void MergeHeaders(Node dest, Node src, string key, long time)
    {
        var old = dest.Find(key)?.Value;
        var next = old?.Copy() ?? new Node(22);
        var from = src?.Find(key)?.Value;
        if (next.Tag != 22 || (from != null && from.Tag != 22)) throw Invalid();
        bool changed = false;
        for (int i = next.Items.Count - 1; i > 0; i -= 2)
            if (OverviewHeader(next.Items[i])) { next.Items.RemoveRange(i - 1, 2); changed = true; }
        if (from != null)
            for (int i = 1; i < from.Items.Count; i += 2)
                if (OverviewHeader(from.Items[i]))
                {
                    next.Items.Add(from.Items[i - 1]);
                    next.Items.Add(from.Items[i]);
                    changed = true;
                }
        if (changed) Set(dest, key, Stamped(next, time));
    }

    internal void Require(bool account)
    {
        var section = root.Find(account ? "overview" : "windows");
        if (section?.Tag != 22 || section.Items.Count == 0) throw Invalid();
    }

    public static byte[] Merge(byte[] source, byte[] target, bool account, bool overview, bool layout, bool full, long time)
    {
        var src = new BlueSettings(source);
        var dst = new BlueSettings(target);
        src.Require(account);
        dst.Require(account);
        if (full) return source;
        if (account && !overview || !account && !layout && !overview) return target;
        void Section(string key)
        {
            var section = src.root.Find(key)?.Copy();
            if (section != null)
            {
                if (section.Tag != 22) throw Invalid();
                for (int i = 0; i < section.Items.Count; i += 2)
                    section.Items[i] = Stamped(section.Items[i].Value, time);
            }
            Set(dst.root, key, section, src.root);
        }
        void Fields(string key, params string[] fields)
        {
            var from = src.root.Find(key);
            var to = dst.root.Find(key)?.Copy() ?? new Node(22);
            foreach (string field in fields)
            {
                if (!account) MergeHeaders(to, from, field, time);
                else Set(to, field, from?.Find(field) is Node v ? Stamped(v.Value, time) : null, from);
            }
            if (to.Items.Count > 0 || dst.root.Find(key) != null) Set(dst.root, key, to);
        }
        if (account)
        {
            Section("overview");
            Section("defaultoverview");
            Fields("ui", "overviewProfileName");
            Fields("tabgroups", "overviewTabs", "overviewTabs_names");
        }
        else
        {
            if (layout) Section("windows");
            if (overview) Fields("ui", "SortHeadersSettings2", "SortHeadersSizes");
        }
        byte[] data = dst.Encode();
        if (!new BlueSettings(data).Encode().SequenceEqual(data)) throw Invalid();
        return data;
    }
}
