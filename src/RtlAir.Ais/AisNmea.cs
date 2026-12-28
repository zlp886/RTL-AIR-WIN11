namespace RtlAir.Ais;

/// <summary>
/// Reads AIS messages written as text sentences ("!AIVDM,..."), the form in which other receivers pass them on
/// and in which published examples are written. Used to check the decoder against known messages.
/// テキストの文（"!AIVDM,..."）として書かれた AIS メッセージを読む。他の受信機がメッセージを引き渡すときの形式で、
/// 公開されている例もこの形式で書かれている。既知のメッセージで復号器を確かめるのに使う。
/// </summary>
public static class AisNmea
{
    /// <summary>
    /// Turns the sentences of one message, in order, into its payload bytes.
    /// Returns null when a sentence is malformed or its checksum is wrong.
    /// 1 件のメッセージを構成する文を順に受け取り、ペイロードのバイト列にする。
    /// 文の形式が不正な場合や、チェックサムが合わない場合は null を返す。
    /// </summary>
    public static byte[]? Payload(params string[] sentences)
    {
        var bits = new List<bool>();
        foreach (string sentence in sentences)
        {
            string text = sentence.Trim();
            int star = text.LastIndexOf('*');
            if (text.Length < 2 || text[0] != '!' || star < 0 || !HasValidChecksum(text, star))
            {
                return null;
            }
            // !AIVDM, sentence count, sentence number, sequence id, channel, payload, fill bits
            // !AIVDM、文の総数、文の番号、連番、チャンネル、ペイロード、詰めビット数
            string[] fields = text[1..star].Split(',');
            if (fields.Length != 7 || !fields[0].EndsWith("VDM", StringComparison.Ordinal) && !fields[0].EndsWith("VDO", StringComparison.Ordinal)
                || !int.TryParse(fields[6], out int fill) || fill is < 0 or > 5)
            {
                return null;
            }
            foreach (char c in fields[5])
            {
                // Each character carries six bits: "0" to "W" are 0 to 39, "`" to "w" are 40 to 63.
                // 1 文字が 6 ビットを運ぶ：「0」～「W」が 0～39、「`」～「w」が 40～63。
                int value = c - 48;
                if (value > 40)
                {
                    value -= 8;
                }
                if (value is < 0 or > 63)
                {
                    return null;
                }
                for (int n = 5; n >= 0; n--)
                {
                    bits.Add((value >> n & 1) != 0);
                }
            }
            bits.RemoveRange(bits.Count - fill, fill);
        }

        var payload = new byte[(bits.Count + 7) / 8];
        for (int n = 0; n < bits.Count; n++)
        {
            if (bits[n])
            {
                payload[n >> 3] |= (byte)(0x80 >> (n & 7));
            }
        }
        return payload;
    }

    // The two hexadecimal digits after "*" are the exclusive-or of every character between "!" and "*".
    // 「*」の後の 16 進 2 桁は、「!」と「*」の間にあるすべての文字の排他的論理和。
    private static bool HasValidChecksum(string text, int star)
    {
        int sum = 0;
        for (int n = 1; n < star; n++)
        {
            sum ^= text[n];
        }
        return text.Length >= star + 3
            && int.TryParse(text.AsSpan(star + 1, 2), System.Globalization.NumberStyles.HexNumber, null, out int expected)
            && expected == sum;
    }
}
