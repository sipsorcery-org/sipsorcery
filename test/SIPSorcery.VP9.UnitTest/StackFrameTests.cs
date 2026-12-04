//-----------------------------------------------------------------------------
// Filename: StackFrameTests.cs
//
// Description: Checks the translated code's IL for reads through a pointer
// whose value is thrown away (C's (void)p->f, a constant 0 times p->f, a local
// nothing reads). Roslyn keeps such a read, for its null check, as a load of
// the whole struct then pop. CoreCLR's JIT turns that into a null check, but
// Mono (Unity) copies the struct onto the stack: VP9_COMP is over 900 KB, so
// one of these overflowed a 1 MB thread stack on the first inter frame.
// refharness/tools/patches.py discarded_reads() removes them on regeneration.
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 04 Dec 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Xunit;

namespace SIPSorcery.VP9.UnitTest;

public class StackFrameTests
{
    /// <summary>The biggest struct a discarded load may copy. The ones left are a few
    /// bytes (an MV, a TileInfo), from unused locals libvpx declares.</summary>
    private const int MAX_DISCARDED_LOAD = 1024;

    private static readonly Dictionary<short, OpCode> s_opCodes = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(f => (OpCode)f.GetValue(null)!)
        .ToDictionary(o => o.Value);

    private static readonly MethodInfo s_sizeOf = typeof(Unsafe).GetMethod(nameof(Unsafe.SizeOf))!;

    [Fact]
    public void NoLargeStructLoadIsDiscarded()
    {
        var found = new List<string>();
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static |
                                 BindingFlags.Instance | BindingFlags.DeclaredOnly;
        foreach (var type in typeof(VP9Codec).Assembly.GetTypes())
        {
            foreach (MethodBase method in type.GetMethods(all).Cast<MethodBase>().Concat(type.GetConstructors(all)))
            {
                var il = method.GetMethodBody()?.GetILAsByteArray();
                if (il == null)
                {
                    continue;
                }
                foreach (var (offset, struct_) in DiscardedLoads(method, il))
                {
                    int size = (int)s_sizeOf.MakeGenericMethod(struct_).Invoke(null, null)!;
                    if (size > MAX_DISCARDED_LOAD)
                    {
                        found.Add($"{type.Name}.{method.Name} IL_{offset:x4}: {struct_.Name}, {size} bytes");
                    }
                }
            }
        }
        Assert.True(found.Count == 0, "Whole-struct loads thrown away (see patches.py discarded_reads):\n" +
            string.Join("\n", found));
    }

    /// <summary>Each ldobj of a struct that the next instruction pops.</summary>
    private static IEnumerable<(int offset, Type struct_)> DiscardedLoads(MethodBase method, byte[] il)
    {
        int pos = 0;
        (int offset, int token)? lastLdobj = null;
        while (pos < il.Length)
        {
            int start = pos;
            short value = il[pos] == 0xFE ? (short)(0xFE00 | il[pos + 1]) : il[pos];
            pos += il[pos] == 0xFE ? 2 : 1;
            var op = s_opCodes[value];
            if (op == OpCodes.Pop && lastLdobj is { } ld)
            {
                var t = method.Module.ResolveType(ld.token, method.DeclaringType?.GetGenericArguments(),
                    method.IsGenericMethod ? method.GetGenericArguments() : null);
                if (t.IsValueType && !t.ContainsGenericParameters)
                {
                    yield return (ld.offset, t);
                }
            }
            lastLdobj = op == OpCodes.Ldobj ? (start, BitConverter.ToInt32(il, pos)) : null;
            pos += op.OperandType switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(il, pos),
                _ => 4,
            };
        }
    }
}
