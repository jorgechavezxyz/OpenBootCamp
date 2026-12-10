/*++

Module Name:

    driver.h

Abstract:

    This file contains the driver definitions.

Environment:

    Kernel-mode Driver Framework

--*/

#pragma once

#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <ntddk.h>
#include <wdf.h>
#include <usb.h>
#include <wdfusb.h>
#include <initguid.h>

#include "Device.h"
#include "Queue.h"
#include "Trace.h"

#include <Dfr.h>
#include <DFRHostIo.h>

EXTERN_C_START

//
// WDFDRIVER Events
//

DRIVER_INITIALIZE DriverEntry;
EVT_WDF_DRIVER_DEVICE_ADD DFRDisplayKmEvtDeviceAdd;
EVT_WDF_OBJECT_CONTEXT_CLEANUP DFRDisplayKmEvtDriverContextCleanup;

EXTERN_C_END
