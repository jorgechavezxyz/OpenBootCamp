#include <windows.h>
#include <winusb.h>
#include <stdio.h>

int wmain(int argc, wchar_t **argv)
{
    if (argc != 2) return 1;
    HANDLE file = CreateFileW(argv[1], GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE,
        NULL, OPEN_EXISTING, FILE_FLAG_OVERLAPPED, NULL);
    if (file == INVALID_HANDLE_VALUE) { printf("CreateFile: %lu\n", GetLastError()); return 2; }
    WINUSB_INTERFACE_HANDLE usb;
    if (!WinUsb_Initialize(file, &usb)) { printf("Initialize: %lu\n", GetLastError()); CloseHandle(file); return 3; }
    USB_INTERFACE_DESCRIPTOR desc;
    if (!WinUsb_QueryInterfaceSettings(usb, 0, &desc)) { printf("Interface: %lu\n", GetLastError()); return 4; }
    UCHAR out = 0;
    for (UCHAR i = 0; i < desc.bNumEndpoints; ++i) {
        WINUSB_PIPE_INFORMATION pipe;
        if (WinUsb_QueryPipe(usb, 0, i, &pipe)) {
            printf("Pipe %02x type %d max packet %u\n", pipe.PipeId, pipe.PipeType, pipe.MaximumPacketSize);
            if (pipe.PipeType == UsbdPipeTypeBulk && !(pipe.PipeId & 0x80)) out = pipe.PipeId;
        }
    }
    if (!out) return 5;
    ULONG timeout = 1500;
    if (!WinUsb_SetPipePolicy(usb, out, PIPE_TRANSFER_TIMEOUT, sizeof(timeout), &timeout)) return 6;
    ULONG command[8] = { 0x15120002, 0, 0, 16, 0x47494e46, 0, 0, 16 };
    ULONG actual = 0;
        OVERLAPPED request = { 0 };
    request.hEvent = CreateEventW(NULL, TRUE, FALSE, NULL);
    if (!request.hEvent) return 8;
    BOOL ok = WinUsb_WritePipe(usb, out, (PUCHAR)command, sizeof(command), NULL, &request);
    if (ok || GetLastError() == ERROR_IO_PENDING)
        ok = WinUsb_GetOverlappedResult(usb, &request, &actual, TRUE);
    DWORD error = ok ? 0 : GetLastError();
    CloseHandle(request.hEvent);
    printf("Native GINF write: %s; %lu bytes, Win32 %lu\n", ok ? "success" : "failure", actual, error);
    WinUsb_Free(usb);
    CloseHandle(file);
    return ok ? 0 : 7;
}
