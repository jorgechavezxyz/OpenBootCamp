#include <Driver.h>
#include "DfrTransport.tmh"

// Keep each USB buffer resident until its synchronous request completes.
static NTSTATUS Transfer(WDFUSBPIPE Pipe, BOOLEAN Read, PVOID Buffer, ULONG Size, PULONG Bytes)
{
    if (!Pipe || !Buffer || !Size || !Bytes)
        return STATUS_INVALID_PARAMETER;
    *Bytes = 0;
    WDFMEMORY Memory;
    PVOID TransferBuffer;
    NTSTATUS Status = WdfMemoryCreate(WDF_NO_OBJECT_ATTRIBUTES, NonPagedPoolNx,
        POOL_TAG, Size, &Memory, &TransferBuffer);
    if (!NT_SUCCESS(Status))
        return Status;

    WDF_MEMORY_DESCRIPTOR Descriptor;
    WDF_MEMORY_DESCRIPTOR_INIT_HANDLE(&Descriptor, Memory, NULL);
    WDF_REQUEST_SEND_OPTIONS Options;
    WDF_REQUEST_SEND_OPTIONS_INIT(&Options, WDF_REQUEST_SEND_OPTION_TIMEOUT);
    WDF_REQUEST_SEND_OPTIONS_SET_TIMEOUT(&Options, WDF_REL_TIMEOUT_IN_MS(DFR_USB_TIMEOUT_MS));
    if (Read) {
        Status = WdfUsbTargetPipeReadSynchronously(Pipe, NULL, &Options, &Descriptor, Bytes);
        if (NT_SUCCESS(Status) && *Bytes <= Size)
            RtlCopyMemory(Buffer, TransferBuffer, *Bytes);
    } else {
        RtlCopyMemory(TransferBuffer, Buffer, Size);
        Status = WdfUsbTargetPipeWriteSynchronously(Pipe, NULL, &Options, &Descriptor, Bytes);
    }
    WdfObjectDelete(Memory);
    if (NT_SUCCESS(Status) && (*Bytes > Size || (!Read && *Bytes != Size)))
        Status = STATUS_DEVICE_DATA_ERROR;
    return Status;
}

NTSTATUS DFRDisplaySendBufferSynchronously(PDEVICE_CONTEXT Context, PVOID Buffer, ULONG Size)
{
    ULONG Bytes;
    return Transfer(Context->BulkPipeOut, FALSE, Buffer, Size, &Bytes);
}

NTSTATUS DFRDisplayGetBufferSynchronously(PDEVICE_CONTEXT Context, PVOID Buffer, ULONG Size, PULONG Bytes)
{
    return Transfer(Context->BulkPipeIn, TRUE, Buffer, Size, Bytes);
}

NTSTATUS
DFRDisplaySendGenericRequestAndForget(
	_In_ PDEVICE_CONTEXT pDeviceContext,
	_In_ UINT32 RequestKey
)
{
	NTSTATUS Status = STATUS_SUCCESS;
	DFR_GENERIC_REQUEST DfrRequest;

	if (NULL == pDeviceContext) {
		Status = STATUS_INVALID_PARAMETER;
		goto exit;
	}

	DfrBuildGenericRequest(&DfrRequest, RequestKey);

	Status = DFRDisplaySendBufferSynchronously(
		pDeviceContext,
		&DfrRequest,
		sizeof(DfrRequest)
	);

	if (!NT_SUCCESS(Status)) {
		TraceEvents(
			TRACE_LEVEL_ERROR, TRACE_DRIVER,
			"%!FUNC! DFRDisplaySendBufferSynchronously with %!STATUS!",
			Status
		);
		goto exit;
	}

exit:
	return Status;
}
