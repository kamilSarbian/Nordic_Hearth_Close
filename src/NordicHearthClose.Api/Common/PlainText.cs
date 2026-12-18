using System.Xml;

namespace NordicHearthClose.Api.Common;

/// <summary>The one rule for text that enters through the webhook and leaves in the SAF-T file.</summary>
public static class PlainText
{
    /// <summary>
    /// True when XML 1.0 can carry every character and none is a control character other than
    /// tab, line feed and carriage return.
    /// </summary>
    public static bool IsValid(string value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                i++;
            }
            else if (!XmlConvert.IsXmlChar(c) || (char.IsControl(c) && c is not ('\t' or '\n' or '\r')))
            {
                return false;
            }
        }

        return true;
    }
}
