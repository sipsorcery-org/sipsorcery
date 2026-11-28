//-----------------------------------------------------------------------------
// Filename: AssemblyInfo.cs
//
// Description: The test classes run one at a time. DecoderCorpusTests and
// EncoderTests check for leaks with vpx_mem's live allocation count, which is
// process-wide, so a class running beside them (they all allocate through
// vpx_mem) would change it under them.
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 28 Nov 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]
