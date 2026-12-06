using System.Globalization;
using Windows.Foundation;
using Windows.Graphics.Imaging;

namespace IBEGA.Kompressor.Infrastructure.Services;

/// <summary>
/// Lee y escribe la orientación EXIF. Si el codificador no puede guardarla,
/// <see cref="ApplyPixelTransform"/> la aplica a los píxeles.
/// </summary>
internal static class BitmapOrientation
{
    private static readonly string[] Keys =
    [
        "System.Photo.Orientation",
        "/app1/ifd/{ushort=274}",
        "/ifd/{ushort=274}"
    ];

    public static async Task<ushort> ReadAsync(BitmapPropertiesView properties)
    {
        try
        {
            var found = await properties.GetPropertiesAsync(Keys);
            foreach (var key in Keys)
            {
                if (!found.ContainsKey(key) || found[key].Value == null)
                {
                    continue;
                }

                try
                {
                    var value = Convert.ToUInt16(found[key].Value, CultureInfo.InvariantCulture);
                    return value == 0 ? (ushort)1 : value;
                }
                catch (Exception ex) when (ex is InvalidCastException or FormatException or OverflowException)
                {
                    // La siguiente ruta puede traer el mismo dato en otro tipo.
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Un formato sin metadatos no tiene orientación que aplicar.
        }

        return 1;
    }

    public static async Task<bool> TryWriteAsync(BitmapEncoder encoder, ushort orientation)
    {
        if (orientation == 0)
        {
            orientation = 1;
        }

        if (await TrySetAsync(encoder, "System.Photo.Orientation", orientation))
        {
            return true;
        }

        return await TrySetAsync(encoder, "/app1/ifd/{ushort=274}", orientation);
    }

    public static void ApplyPixelTransform(BitmapEncoder encoder, ushort orientation)
    {
        switch (orientation)
        {
            case 2:
                encoder.BitmapTransform.Flip = BitmapFlip.Horizontal;
                break;
            case 3:
                encoder.BitmapTransform.Rotation = BitmapRotation.Clockwise180Degrees;
                break;
            case 4:
                encoder.BitmapTransform.Flip = BitmapFlip.Vertical;
                break;
            case 5:
                encoder.BitmapTransform.Rotation = BitmapRotation.Clockwise270Degrees;
                encoder.BitmapTransform.Flip = BitmapFlip.Horizontal;
                break;
            case 6:
                encoder.BitmapTransform.Rotation = BitmapRotation.Clockwise90Degrees;
                break;
            case 7:
                encoder.BitmapTransform.Rotation = BitmapRotation.Clockwise90Degrees;
                encoder.BitmapTransform.Flip = BitmapFlip.Horizontal;
                break;
            case 8:
                encoder.BitmapTransform.Rotation = BitmapRotation.Clockwise270Degrees;
                break;
        }
    }

    private static async Task<bool> TrySetAsync(BitmapEncoder encoder, string key, ushort orientation)
    {
        try
        {
            var set = new BitmapPropertySet
            {
                [key] = new BitmapTypedValue(orientation, PropertyType.UInt16)
            };
            await encoder.BitmapProperties.SetPropertiesAsync(set);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }
}
