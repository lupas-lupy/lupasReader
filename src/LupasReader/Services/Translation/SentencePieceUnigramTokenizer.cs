using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace LupasReader.Services.Translation;

/// <summary>
/// Lightweight SentencePiece Unigram tokenizer (protobuf ModelProto reader + Viterbi segmentation)
/// used for Opus-MT .spm models alongside Microsoft.ML.Tokenizers for BPE models.
/// </summary>
internal sealed class SentencePieceUnigramTokenizer
{
    private const float UnknownCharPenalty = -100f;

    private readonly Dictionary<string, float> _scores;
    private readonly int _maxPieceLen;

    private SentencePieceUnigramTokenizer(Dictionary<string, float> scores, int maxPieceLen)
    {
        _scores = scores;
        _maxPieceLen = Math.Max(1, maxPieceLen);
    }

    public static SentencePieceUnigramTokenizer Load(Stream stream)
    {
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        ReadOnlySpan<byte> data = ms.GetBuffer().AsSpan(0, (int)ms.Length);

        var scores = new Dictionary<string, float>(StringComparer.Ordinal);
        int maxLen = 1;
        int pos = 0;

        while (pos < data.Length)
        {
            ulong tag = ReadVarint(data, ref pos);
            int field = (int)(tag >> 3);
            int wireType = (int)(tag & 0x7);

            if (field == 1 && wireType == 2)
            {
                int len = ReadLength(data, ref pos);
                ReadOnlySpan<byte> msg = data.Slice(pos, len);
                pos += len;
                ParseSentencePiece(msg, scores, ref maxLen);
            }
            else
            {
                SkipField(data, ref pos, wireType);
            }
        }

        return new SentencePieceUnigramTokenizer(scores, maxLen);
    }

    public IReadOnlyList<string> EncodeToPieces(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return Array.Empty<string>();

        string normalized = Normalize(text);
        if (normalized.Length == 0)
            return Array.Empty<string>();

        int n = normalized.Length;
        ReadOnlySpan<char> span = normalized.AsSpan();
        var lookup = _scores.GetAlternateLookup<ReadOnlySpan<char>>();
        var bestScore = new float[n + 1];
        var bestLen = new int[n + 1];
        Array.Fill(bestScore, float.NegativeInfinity);
        bestScore[0] = 0f;

        for (int i = 0; i < n; i++)
        {
            if (float.IsNegativeInfinity(bestScore[i]))
                continue;

            int limit = Math.Min(n - i, _maxPieceLen);
            bool matchedAny = false;

            for (int len = 1; len <= limit; len++)
            {
                if (i + len < n && char.IsLowSurrogate(span[i + len]) && char.IsHighSurrogate(span[i + len - 1]))
                    continue;

                if (lookup.TryGetValue(span.Slice(i, len), out float score))
                {
                    float cand = bestScore[i] + score;
                    if (cand > bestScore[i + len])
                    {
                        bestScore[i + len] = cand;
                        bestLen[i + len] = len;
                    }
                    matchedAny = true;
                }
            }

            int step = i + 1 < n && char.IsSurrogatePair(span[i], span[i + 1]) ? 2 : 1;
            if (!matchedAny || float.IsNegativeInfinity(bestScore[i + step]))
            {
                float fallback = bestScore[i] + UnknownCharPenalty;
                if (fallback > bestScore[i + step])
                {
                    bestScore[i + step] = fallback;
                    bestLen[i + step] = step;
                }
            }
        }

        var pieces = new List<string>();
        int cur = n;
        while (cur > 0)
        {
            int len = Math.Max(1, bestLen[cur]);
            int start = cur - len;
            pieces.Add(normalized.Substring(start, len));
            cur = start;
        }

        pieces.Reverse();
        return pieces;
    }

    private static string Normalize(string text)
    {
        var sb = new StringBuilder(text.Length + 1);
        sb.Append('\u2581');
        bool prevSpace = true;

        foreach (char c in text.Trim().Normalize(NormalizationForm.FormKC))
        {
            if (char.IsWhiteSpace(c))
            {
                if (!prevSpace)
                {
                    sb.Append('\u2581');
                    prevSpace = true;
                }
            }
            else
            {
                sb.Append(c);
                prevSpace = false;
            }
        }

        return sb.ToString();
    }

    private static void ParseSentencePiece(
        ReadOnlySpan<byte> msg,
        Dictionary<string, float> scores,
        ref int maxLen)
    {
        string? piece = null;
        float score = 0f;
        int type = 1; // NORMAL

        int pos = 0;
        while (pos < msg.Length)
        {
            ulong tag = ReadVarint(msg, ref pos);
            int field = (int)(tag >> 3);
            int wireType = (int)(tag & 0x7);

            if (field == 1 && wireType == 2)
            {
                int len = ReadLength(msg, ref pos);
                piece = Encoding.UTF8.GetString(msg.Slice(pos, len));
                pos += len;
            }
            else if (field == 2 && wireType == 5)
            {
                if (msg.Length - pos < 4)
                    throw new InvalidDataException("Truncated fixed32 field in SentencePiece model.");
                uint bits = BinaryPrimitives.ReadUInt32LittleEndian(msg.Slice(pos, 4));
                score = BitConverter.Int32BitsToSingle((int)bits);
                pos += 4;
            }
            else if (field == 3 && wireType == 0)
            {
                type = (int)ReadVarint(msg, ref pos);
            }
            else
            {
                SkipField(msg, ref pos, wireType);
            }
        }

        // Keep NORMAL (1) and USER_DEFINED (4) pieces with finite scores
        if (!string.IsNullOrEmpty(piece) && (type == 1 || type == 4) && float.IsFinite(score))
        {
            scores.TryAdd(piece, score);
            if (piece.Length > maxLen)
                maxLen = piece.Length;
        }
    }

    private static ulong ReadVarint(ReadOnlySpan<byte> data, ref int pos)
    {
        ulong result = 0;
        int shift = 0;
        while (pos < data.Length)
        {
            if (shift >= 64)
                throw new InvalidDataException("Varint overflow in SentencePiece model.");

            byte b = data[pos++];
            if (shift == 63 && (b & 0xFE) != 0)
                throw new InvalidDataException("Varint overflow in SentencePiece model.");

            result |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0)
                return result;
            shift += 7;
        }
        throw new InvalidDataException("Truncated varint in SentencePiece model.");
    }

    private static int ReadLength(ReadOnlySpan<byte> data, ref int pos)
    {
        ulong rawLen = ReadVarint(data, ref pos);
        if (rawLen > (ulong)(data.Length - pos))
            throw new InvalidDataException("Length-delimited field exceeds remaining bytes in SentencePiece model.");
        return (int)rawLen;
    }

    private static void SkipField(ReadOnlySpan<byte> data, ref int pos, int wireType)
    {
        switch (wireType)
        {
            case 0:
                ReadVarint(data, ref pos);
                break;
            case 1:
                if (data.Length - pos < 8)
                    throw new InvalidDataException("Truncated fixed64 field in SentencePiece model.");
                pos += 8;
                break;
            case 2:
                int len = ReadLength(data, ref pos);
                pos += len;
                break;
            case 5:
                if (data.Length - pos < 4)
                    throw new InvalidDataException("Truncated fixed32 field in SentencePiece model.");
                pos += 4;
                break;
            default:
                throw new InvalidDataException($"Unsupported protobuf wire type {wireType}.");
        }
    }
}
