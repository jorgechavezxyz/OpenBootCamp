#include <Dfr.h>
#include <string.h>

static int DfrValidResponseHeader(uint32_t Header)
{
    return Header == DFR_DEVICE_RESPONSE_HEADER ||
        Header == DFR_DEVICE_RESPONSE_HEADER_V2;
}

void DfrBuildGenericRequest(DFR_GENERIC_REQUEST *Request, uint32_t RequestKey)
{
    memset(Request, 0, sizeof(*Request));
    Request->Header.RequestHeader = DFR_DEVICE_REQUEST_HEADER;
    Request->Header.RequestLength = sizeof(Request->Content);
    Request->Content.RequestKey = RequestKey;
    Request->Content.End = DFR_GENERIC_REQUEST_END;
}

size_t DfrFrameRequestSize(size_t PixelBytes)
{
    const size_t Overhead = sizeof(DFR_UPDATE_FB_REQUEST) + DFR_FRAME_FOOTER_BYTES;
    if (PixelBytes > SIZE_MAX - Overhead - 15) {
        return 0;
    }
    // The 24-bit envelope length and the device's 16-byte message alignment.
    size_t Size = (PixelBytes + Overhead + 15) & ~(size_t)15;
    if (Size - sizeof(DFR_GENERIC_REQUEST_HEADER) > 0x00ffffff) {
        return 0;
    }
    return Size;
}

int DfrBuildFrameRequest(void *Buffer, size_t Capacity, uint64_t FrameId,
    uint16_t X, uint16_t Y, uint16_t Width, uint16_t Height,
    const void *Pixels, size_t PixelBytes)
{
    size_t Size = DfrFrameRequestSize(PixelBytes);
    if (!Buffer || !Pixels || !Size || Capacity < Size || !Width || !Height ||
        PixelBytes != (size_t)Width * Height * DFR_FRAMEBUFFER_PIXEL_BYTES) {
        return 0;
    }

    memset(Buffer, 0, Size);
    PDFR_UPDATE_FB_REQUEST Request = (PDFR_UPDATE_FB_REQUEST)Buffer;
    Request->Header.RequestHeader = DFR_DEVICE_UPDATE_FB_REQUEST_HEADER;
    Request->Header.Reserved1 = DFR_DEVICE_UPDATE_FB_REQUEST_RSVD_VALUE_1;
    Request->Header.RequestLength = (uint32_t)(Size - sizeof(Request->Header));
    Request->Content.Reserved0 = DFR_DEVICE_UPDATE_FB_CONTENT_RSVD_VALUE_0;
    Request->Content.FrameId = (uint8_t)FrameId;
    Request->Content.BeginX = X;
    Request->Content.BeginY = Y;
    Request->Content.Width = Width;
    Request->Content.Height = Height;
    Request->Content.BufferSize = (uint32_t)PixelBytes;

    uint8_t *Payload = (uint8_t *)Buffer + sizeof(*Request);
    memcpy(Payload, Pixels, PixelBytes);
    uint8_t *Footer = Payload + PixelBytes;
    const uint32_t EndRectangle = 0x0000fffe;
    const uint32_t FrameIdTag = 0x00080001;
    const uint32_t TimestampTag = 0x00080002;
    const uint32_t EndFrame = 0x0000ffff;
    memcpy(Footer + 12, &EndRectangle, sizeof(EndRectangle));
    memcpy(Footer + 28, &FrameIdTag, sizeof(FrameIdTag));
    memcpy(Footer + 32, &FrameId, sizeof(FrameId));
    memcpy(Footer + 52, &TimestampTag, sizeof(TimestampTag));
    memcpy(Footer + 76, &EndFrame, sizeof(EndFrame));
    return 1;
}

int DfrValidateInformation(const DFR_INFORMATION *Information, size_t Length)
{
    if (!(Information && Length == sizeof(*Information) &&
        DfrValidResponseHeader(Information->ResponseHeader) &&
        Information->ResponseMessageKey == DFR_GET_INFO_KEY &&
        Information->Width > 0 && Information->Width <= UINT16_MAX &&
        Information->Height > 0 && Information->Height <= UINT16_MAX &&
        Information->PixelFormat == DFR_FRAMEBUFFER_FORMAT &&
        DfrFrameRequestSize((size_t)Information->Width * Information->Height *
            DFR_FRAMEBUFFER_PIXEL_BYTES) != 0)) {
        return 0;
    }
    if (Information->ResponseHeader == DFR_DEVICE_RESPONSE_HEADER_V2) {
        uint32_t RowBytes;
        memcpy(&RowBytes, Information->Reserved5 + 1, sizeof(RowBytes));
        return (Information->Reserved2 >> 32) == sizeof(*Information) - 16 &&
            Information->Rev == sizeof(*Information) - 16 &&
            Information->Reserved5[0] == 24 &&
            RowBytes == Information->Width * DFR_FRAMEBUFFER_PIXEL_BYTES;
    }
    return 1;
}

int DfrValidateFrameAcknowledgement(
    const DFR_FRAMEBUFFER_UPDATE_RESPONSE *Response, size_t Length,
    uint64_t FrameId)
{
    return Response && Length == sizeof(*Response) &&
        DfrValidResponseHeader(Response->ResponseHeader) &&
        Response->ResponseMessageKey == DFR_FRAMEBUFFER_UPDATED_KEY &&
        Response->FrameId == FrameId &&
        (Response->ResponseHeader != DFR_DEVICE_RESPONSE_HEADER_V2 ||
            ((Response->Reserved2 >> 32) == sizeof(*Response) - 16 &&
             Response->Rev == sizeof(*Response) - 16));
}
