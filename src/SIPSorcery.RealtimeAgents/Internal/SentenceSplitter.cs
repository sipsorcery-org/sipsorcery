//-----------------------------------------------------------------------------
// Filename: SentenceSplitter.cs
//
// Description: Cuts a model's streamed reply into sentences, so synthesis can
// start on the first sentence while the rest is still being generated (the
// overlap WebRTCMaxHeadroom gets from its sentence channel).
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 29 Nov 2026  Aaron Clauson   Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Text;

namespace SIPSorcery.RealtimeAgents;

/// <summary>
/// Accumulates streamed text and hands back whole sentences. A sentence ends
/// at . ! ? or … followed by whitespace (so "3.5" and "..." mid-sentence
/// don't split), or at a line break. Common abbreviations and initials don't
/// end a sentence. A run with no sentence end is cut at a comma or space
/// after <see cref="MaxLength"/> characters, so a model that never stops for
/// breath doesn't hold up speech.
/// </summary>
internal sealed class SentenceSplitter
{
    public const int MaxLength = 200;

    private static readonly HashSet<string> Abbreviations = new(StringComparer.OrdinalIgnoreCase)
    {
        "mr", "mrs", "ms", "dr", "prof", "st", "sr", "jr", "vs", "e.g", "i.e", "approx"
    };

    private readonly StringBuilder _buffer = new();

    /// <summary>Adds streamed text and returns any sentences it completes.</summary>
    public IReadOnlyList<string> Append(string text)
    {
        var sentences = new List<string>();
        if (string.IsNullOrEmpty(text))
        {
            return sentences;
        }

        _buffer.Append(text);

        int start = 0;
        for (int i = 0; i < _buffer.Length; i++)
        {
            char c = _buffer[i];

            if (c == '\n' || c == '\r')
            {
                Emit(sentences, start, i);
                start = i + 1;
                continue;
            }

            if (!IsTerminator(c))
            {
                continue;
            }

            // Closing quotes and brackets belong to the sentence they end.
            int end = i + 1;
            while (end < _buffer.Length && IsCloser(_buffer[end]))
            {
                end++;
            }

            // Undecided until the next character arrives: it might be "3.5".
            if (end >= _buffer.Length || !char.IsWhiteSpace(_buffer[end]))
            {
                continue;
            }

            if (c == '.' && IsAbbreviation(start, i))
            {
                continue;
            }

            Emit(sentences, start, end);
            start = end;
            i = end - 1;
        }

        _buffer.Remove(0, start);

        while (_buffer.Length > MaxLength)
        {
            int cut = LastBreak(MaxLength);
            Emit(sentences, 0, cut);
            _buffer.Remove(0, cut);
        }

        return sentences;
    }

    /// <summary>Returns whatever is left once the stream ends, or null if nothing is.</summary>
    public string? Flush()
    {
        var rest = _buffer.ToString().Trim();
        _buffer.Clear();
        return rest.Length > 0 ? rest : null;
    }

    private void Emit(List<string> sentences, int start, int end)
    {
        var sentence = _buffer.ToString(start, end - start).Trim();
        if (sentence.Length > 0)
        {
            sentences.Add(sentence);
        }
    }

    private bool IsAbbreviation(int sentenceStart, int dot)
    {
        int wordStart = dot;
        while (wordStart > sentenceStart && (char.IsLetter(_buffer[wordStart - 1]) || _buffer[wordStart - 1] == '.'))
        {
            wordStart--;
        }

        var word = _buffer.ToString(wordStart, dot - wordStart);
        if (word.Length == 1 && char.IsUpper(word[0]))
        {
            return true; // An initial: "J. Smith".
        }
        return Abbreviations.Contains(word);
    }

    private int LastBreak(int limit)
    {
        for (int i = limit - 1; i > limit / 2; i--)
        {
            if (_buffer[i] == ',' || _buffer[i] == ';')
            {
                return i + 1;
            }
        }
        for (int i = limit - 1; i > limit / 2; i--)
        {
            if (char.IsWhiteSpace(_buffer[i]))
            {
                return i + 1;
            }
        }
        return limit;
    }

    private static bool IsTerminator(char c) => c == '.' || c == '!' || c == '?' || c == '…';

    private static bool IsCloser(char c) => c == '"' || c == '\'' || c == ')' || c == ']' || c == '”' || c == '’';
}
