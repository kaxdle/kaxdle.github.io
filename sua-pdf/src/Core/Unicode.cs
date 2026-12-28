using System;
using System.Text;

namespace SuaPdf.Core
{
    /// <summary>Text from files is not always sound: half characters, ones that do not exist. Windows refuses to normalise it.</summary>
    internal static class Unicode
    {
        /// <summary>Letters and their accents in one character where there is one.</summary>
        public static string Compose(string s) { return To(s, NormalizationForm.FormC); }

        /// <summary>Letters and their accents apart.</summary>
        public static string Decompose(string s) { return To(s, NormalizationForm.FormD); }

        private static string To(string s, NormalizationForm form)
        {
            try
            {
                return s.IsNormalized(form) ? s : s.Normalize(form);
            }
            catch (ArgumentException)
            {
                return s;
            }
        }

        /// <summary>Whether every character is a whole one and may be shown.</summary>
        public static bool IsSound(string s)
        {
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (char.IsSurrogatePair(s, i)) i++;
                else if (c < 32 || c == 127 || c >= '\uFFFD' || (c >= '\uFDD0' && c <= '\uFDEF') || char.IsSurrogate(c)) return false;
            }
            return true;
        }
    }
}
