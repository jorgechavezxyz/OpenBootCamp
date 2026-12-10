#pragma once

#include <stddef.h>
#include <stdint.h>

#define DFR_DEVICE_REQUEST_HEADER 0x15120002
#define DFR_DEVICE_RESPONSE_HEADER 0x01140000
#define DFR_DEVICE_RESPONSE_HEADER_V2 0x01120002

#define DFR_DEVICE_UPDATE_FB_REQUEST_HEADER 0x00120002
#define DFR_DEVICE_UPDATE_FB_REQUEST_RSVD_VALUE_1 0x00000009

#define DFR_DEVICE_UPDATE_FB_CONTENT_RSVD_VALUE_0 0x00000001

#define DFR_GENERIC_REQUEST_END 0x00000010

#define DFR_GET_INFO_KEY 0x47494e46 // GINF
#define DFR_HOST_READY_KEY 0x52454459 // REDY
#define DFR_CLEAR_SCREEN_KEY 0x434c5244 // CLRD
#define DFR_FRAMEBUFFER_UPDATED_KEY 0x5544434c // UDCL

#define DFR_FRAMEBUFFER_FORMAT 0x52474241 // ABGR, Actually Alpha does not transmit
#define DFR_FRAMEBUFFER_PIXEL_BYTES 3

#define DFR_INIT_GINF_RETRY_MAX 100
#define DFR_FB_UPDATE_RETRANSMIT_MAX 2
#define DFR_USB_TIMEOUT_MS 1000
#define DFR_FRAME_FOOTER_BYTES 80

#pragma pack(push)
#pragma pack(1)
typedef struct _DFR_GENERIC_REQUEST_HEADER {
	uint32_t RequestHeader;
	uint32_t Reserved1;
	uint32_t Reserved2;
	uint32_t RequestLength;
} DFR_GENERIC_REQUEST_HEADER, *PDFR_GENERIC_REQUEST_HEADER;

typedef struct _DFR_GENERIC_REQUEST_CONTENT {
	uint32_t RequestKey;
	uint8_t Reserved[8];
	uint32_t End;
} DFR_GENERIC_REQUEST_CONTENT, *PDFR_GENERIC_REQUEST_CONTENT;

typedef struct _DFR_GENERIC_REQUEST {
	DFR_GENERIC_REQUEST_HEADER Header;
	DFR_GENERIC_REQUEST_CONTENT Content;
} DFR_GENERIC_REQUEST, *PDFR_GENERIC_REQUEST;

typedef struct _DFR_UPDATE_FB_REQUEST_CONTENT {
	uint16_t Reserved0;
	uint8_t FrameId;
	uint8_t Reserved1;
	uint32_t Reserved2;
	uint8_t Reserved3[24];
	uint16_t BeginX;
	uint16_t BeginY;
	uint16_t Width;
	uint16_t Height;
	uint32_t BufferSize;
} DFR_UPDATE_FB_REQUEST_CONTENT, *PDFR_UPDATE_FB_REQUEST_CONTENT;

typedef struct _DFR_UPDATE_FB_REQUEST {
	DFR_GENERIC_REQUEST_HEADER Header;
	DFR_UPDATE_FB_REQUEST_CONTENT Content;
} DFR_UPDATE_FB_REQUEST, *PDFR_UPDATE_FB_REQUEST;

typedef struct _DFR_INFORMATION_RESPONSE {
	uint32_t ResponseHeader;
	uint32_t Reserved1;
	uint64_t Reserved2;
	uint32_t ResponseMessageKey;
	uint32_t Reserved3;
	uint32_t Reserved4;
	uint32_t Rev;
	uint32_t Width;
	uint32_t Height;
	uint8_t  Reserved5[13];
	uint32_t PixelFormat;
	uint8_t  Reserved6[8];
} DFR_INFORMATION, *PDFR_INFORMATION;

typedef struct _DFR_FRAMEBUFFER_UPDATE_RESPONSE {
	uint32_t ResponseHeader;
	uint32_t Reserved1;
	uint64_t Reserved2;
	uint32_t ResponseMessageKey;
	uint32_t Reserved3;
	uint32_t Reserved4;
	uint32_t Rev;
	uint64_t FrameId;
} DFR_FRAMEBUFFER_UPDATE_RESPONSE, *PDFR_FRAMEBUFFER_UPDATE_RESPONSE;
#pragma pack(pop)

// The protocol helpers have no WDF dependency so they can be regression tested.
size_t DfrFrameRequestSize(size_t PixelBytes);
void DfrBuildGenericRequest(DFR_GENERIC_REQUEST *Request, uint32_t RequestKey);
int DfrBuildFrameRequest(void *Buffer, size_t Capacity, uint64_t FrameId,
    uint16_t X, uint16_t Y, uint16_t Width, uint16_t Height,
    const void *Pixels, size_t PixelBytes);
int DfrValidateInformation(const DFR_INFORMATION *Information, size_t Length);
int DfrValidateFrameAcknowledgement(
    const DFR_FRAMEBUFFER_UPDATE_RESPONSE *Response, size_t Length,
    uint64_t FrameId);
