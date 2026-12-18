using System.Globalization;

namespace Serve100.Infrastructure.Resources;

internal static class LocalPvfDeletionCalendar
{
    internal static byte Weekly(string value)
    {
        // Token53F5 ->052E674B accepts unsigned0..6. Tooltip04B343FC maps
        // zero to dstr46802(Sunday), otherwise46795+day(Monday..Saturday).
        // dstr300000144 supplies the06:00 deletion time; this is not a purchase reset.
        return byte.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out byte day)&&day<=6
            ?day:throw new InvalidDataException("Gift weekly deletion day must be a native weekday0..6");
    }
}
