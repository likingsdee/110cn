using System.Text;

namespace Serve100.Protocol;

internal static class ChannelNameEncoding
{
    private static readonly Encoding Encoding=CreateEncoding();
    private static Encoding CreateEncoding()
    {
        System.Text.Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return System.Text.Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
    }

    internal static byte[] Encode(string name)
    {
        if(string.IsNullOrWhiteSpace(name)||name.Any(char.IsControl))throw new ProtocolException("Invalid channel display name");
        byte[] bytes;
        try {bytes=Encoding.GetBytes(name);}
        catch(EncoderFallbackException){throw new ProtocolException("Invalid channel display name encoding");}
        // The directory consumer has a fixed 20-byte C string, including NUL.
        if(bytes.Length>=20)throw new ProtocolException("Channel display name exceeds its encoded field");
        return bytes;
    }
}
