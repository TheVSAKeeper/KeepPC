// Compare the native compiler's view of each Windows declaration with the built C# assembly.
#include <winsock2.h>
#include <ws2tcpip.h>
#include <windows.h>
#include <winioctl.h>
#include <winternl.h>
#include <evntrace.h>
#include <evntcons.h>
#include <iphlpapi.h>
#include <winhttp.h>
#include <pdh.h>
#include <d3dkmthk.h>
#include <cstddef>
#include <cstdio>

#define HEADER(T, M, kind) using Native = T; const char* type = #M; std::printf("%s " #kind " %zu\n", type, sizeof(Native))
#define TYPE(T, M) HEADER(T, M, size)
#define FIELD(member, managed) std::printf("%s " #managed " %zu\n", type, offsetof(Native, member))

// Published in the Power Management API reference, omitted by the user-mode SDK.
// https://learn.microsoft.com/windows/win32/power/processor-power-information-str
struct ProcessorPower {
    ULONG number, maximum, current, limit, maxIdle, currentIdle;
};

static void layouts() {
    {
        TYPE(EVENT_RECORD, RealtimeTrace+Event);
        FIELD(EventHeader.TimeStamp, Timestamp);
        FIELD(EventHeader.ProviderId, Provider);
        FIELD(EventHeader.EventDescriptor.Id, Id);
        FIELD(EventHeader.EventDescriptor.Version, Version);
        FIELD(EventHeader.EventDescriptor.Opcode, Opcode);
        FIELD(BufferContext.ProcessorNumber, Processor);
        FIELD(UserDataLength, Length);
        FIELD(UserData, Data);
    }
    {
        // KeepPC allocates the strings after the fixed portion of EVENT_TRACE_PROPERTIES.
        HEADER(EVENT_TRACE_PROPERTIES, RealtimeTrace+Properties, header);
        FIELD(Wnode.BufferSize, Size);
        FIELD(Wnode.Guid, Id);
        FIELD(Wnode.ClientContext, Clock);
        FIELD(Wnode.Flags, Flags);
        FIELD(LogFileMode, Mode);
        FIELD(FlushTimer, FlushTimer);
        FIELD(EnableFlags, EnableFlags);
        FIELD(EventsLost, EventsLost);
        FIELD(BuffersWritten, BuffersWritten);
        FIELD(RealTimeBuffersLost, BuffersLost);
        FIELD(LoggerNameOffset, LoggerNameOffset);
    }
    {
        TYPE(EVENT_TRACE_LOGFILEW, RealtimeTrace+Log);
        FIELD(LoggerName, LoggerName);
        FIELD(ProcessTraceMode, Mode);
        FIELD(BufferCallback, BufferCallback);
        FIELD(EventRecordCallback, Callback);
    }
    {
        TYPE(MIB_IF_ROW2, NetworkAdapters+InterfaceRow);
        FIELD(InterfaceLuid, Luid);
        FIELD(InterfaceIndex, Index);
        FIELD(InterfaceGuid, Id);
        FIELD(Alias, Alias);
        FIELD(Type, Type);
        FIELD(InterfaceAndOperStatusFlags, Flags);
        FIELD(OperStatus, Status);
        FIELD(ReceiveLinkSpeed, Speed);
        FIELD(InOctets, Received);
        FIELD(OutOctets, Sent);
    }
    {
        TYPE(WINHTTP_CURRENT_USER_IE_PROXY_CONFIG, ProxySettings+UserProxy);
        FIELD(fAutoDetect, AutoDetect);
        FIELD(lpszAutoConfigUrl, Script);
        FIELD(lpszProxy, Proxy);
        FIELD(lpszProxyBypass, Bypass);
    }
    {
        TYPE(WINHTTP_PROXY_INFO, ProxySettings+DefaultProxy);
        FIELD(dwAccessType, AccessType);
        FIELD(lpszProxy, Proxy);
        FIELD(lpszProxyBypass, Bypass);
    }
    {
        TYPE(PDH_FMT_COUNTERVALUE_ITEM_W, Win32+PdhFmtCounterValueItem);
        FIELD(szName, NamePtr);
        FIELD(FmtValue, FmtValue);
    }
    {
        TYPE(PDH_FMT_COUNTERVALUE, Win32+PdhFmtCounterValue);
        FIELD(CStatus, CStatus);
        FIELD(doubleValue, DoubleValue);
    }
    {
        TYPE(ProcessorPower, DeviceInventory+ProcessorPowerInformation);
        FIELD(maximum, MaxMhz);
    }
    {
        TYPE(D3DKMT_OPENADAPTERFROMLUID, GraphicsAdapter+OpenAdapter);
        FIELD(AdapterLuid.LowPart, Low);
        FIELD(AdapterLuid.HighPart, High);
        FIELD(hAdapter, Handle);
    }
    {
        TYPE(D3DKMT_QUERYADAPTERINFO, GraphicsAdapter+QueryInfo);
        FIELD(hAdapter, Handle);
        FIELD(Type, Type);
        FIELD(pPrivateDriverData, Data);
        FIELD(PrivateDriverDataSize, Size);
    }
}

// These contracts are read directly from byte buffers by the x64 sampler.
static_assert(sizeof(void*) == 8);
static_assert(offsetof(MIB_IF_TABLE2, Table) == 8 && sizeof(MIB_IF_ROW2::Alias) == 257 * sizeof(wchar_t));
static_assert(IfOperStatusUnknown == 4 && IfOperStatusUp == 1 && IfOperStatusLowerLayerDown == 7);
static_assert(sizeof(MIB_TCPROW_OWNER_PID) == 24 && offsetof(MIB_TCPROW_OWNER_PID, dwLocalAddr) == 4);
static_assert(sizeof(MIB_TCP6ROW_OWNER_PID) == 56 && offsetof(MIB_TCP6ROW_OWNER_PID, dwLocalPort) == 20);
static_assert(sizeof(MIB_UDPROW_OWNER_PID) == 12 && offsetof(MIB_UDPROW_OWNER_PID, dwLocalPort) == 4);
static_assert(sizeof(MIB_UDP6ROW_OWNER_PID) == 28 && offsetof(MIB_UDP6ROW_OWNER_PID, dwLocalPort) == 20);
static_assert(offsetof(SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX, Processor.GroupMask) == 32);
static_assert(offsetof(SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX, Cache.GroupMask) == 40);
static_assert(sizeof(SYSTEM_PROCESS_INFORMATION) == 256 && offsetof(SYSTEM_PROCESS_INFORMATION, UniqueProcessId) == 80);
static_assert(offsetof(SYSTEM_PROCESS_INFORMATION, ImageName) == 56);
static_assert(offsetof(SYSTEM_THREAD_INFORMATION, ThreadState) == 68 && offsetof(SYSTEM_THREAD_INFORMATION, WaitReason) == 72);
static_assert(offsetof(DISK_GEOMETRY_EX, DiskSize) == 24 && offsetof(STORAGE_DEVICE_DESCRIPTOR, BusType) == 28);
static_assert(sizeof(STORAGE_TEMPERATURE_DATA_DESCRIPTOR) == 40);
static_assert(offsetof(STORAGE_TEMPERATURE_DATA_DESCRIPTOR, CriticalTemperature) == 8);
static_assert(offsetof(STORAGE_TEMPERATURE_DATA_DESCRIPTOR, InfoCount) == 12);
static_assert(offsetof(STORAGE_TEMPERATURE_DATA_DESCRIPTOR, TemperatureInfo[0].Index) == 24);
static_assert(offsetof(STORAGE_TEMPERATURE_DATA_DESCRIPTOR, TemperatureInfo[0].Temperature) == 26);
static_assert(KMTQAITYPE_ADAPTERTYPE == 15 && KMTQAITYPE_GETSEGMENTGROUPSIZE == 42);
static_assert(KMTQAITYPE_ADAPTERPERFDATA == 62 && KMTQAITYPE_ADAPTERPERFDATA_CAPS == 63);
static_assert(KMTQAITYPE_DRIVER_DESCRIPTION == 65 && KMTQAITYPE_DRIVER_DESCRIPTION_RENDER == 66);
static_assert(sizeof(D3DKMT_SEGMENTGROUPSIZEINFO) == 56);
static_assert(offsetof(D3DKMT_SEGMENTGROUPSIZEINFO, LegacyInfo.DedicatedVideoMemorySize) == 8);
static_assert(offsetof(D3DKMT_SEGMENTGROUPSIZEINFO, LegacyInfo.DedicatedSystemMemorySize) == 16);
static_assert(offsetof(D3DKMT_SEGMENTGROUPSIZEINFO, LegacyInfo.SharedSystemMemorySize) == 24);
static_assert(sizeof(D3DKMT_ADAPTER_PERFDATA) == 64 && offsetof(D3DKMT_ADAPTER_PERFDATA, PhysicalAdapterIndex) == 0);
static_assert(offsetof(D3DKMT_ADAPTER_PERFDATA, MemoryFrequency) == 8 && offsetof(D3DKMT_ADAPTER_PERFDATA, FanRPM) == 48);
static_assert(offsetof(D3DKMT_ADAPTER_PERFDATA, Power) == 52 && offsetof(D3DKMT_ADAPTER_PERFDATA, Temperature) == 56);
static_assert(sizeof(D3DKMT_ADAPTER_PERFDATACAPS) == 40 && offsetof(D3DKMT_ADAPTER_PERFDATACAPS, PhysicalAdapterIndex) == 0);
static_assert(offsetof(D3DKMT_ADAPTER_PERFDATACAPS, MaxFanRPM) == 24 && offsetof(D3DKMT_ADAPTER_PERFDATACAPS, TemperatureMax) == 28);

template<typename T>
static T query(D3DKMT_HANDLE handle, KMTQUERYADAPTERINFOTYPE type) {
    T value{};
    D3DKMT_QUERYADAPTERINFO info{handle, type, &value, sizeof(value)};
    return D3DKMTQueryAdapterInfo(&info) == 0 ? value : T{};
}

int main() {
    layouts();
    D3DKMT_ENUMADAPTERS adapters{};
    if (D3DKMTEnumAdapters(&adapters) != 0) return 1;
    for (UINT i = 0; i < adapters.NumAdapters; ++i) {
        const auto& adapter = adapters.Adapters[i];
        const auto memory = query<D3DKMT_SEGMENTGROUPSIZEINFO>(adapter.hAdapter, KMTQAITYPE_GETSEGMENTGROUPSIZE).LegacyInfo;
        const auto sensors = query<D3DKMT_ADAPTER_PERFDATACAPS>(adapter.hAdapter, KMTQAITYPE_ADAPTERPERFDATA_CAPS);
        std::printf("gpu luid_0x%08lx_0x%08lx_phys_0 %llu %llu %llu %lu %lu\n",
            static_cast<ULONG>(adapter.AdapterLuid.HighPart), adapter.AdapterLuid.LowPart, memory.DedicatedVideoMemorySize,
            memory.DedicatedSystemMemorySize, memory.SharedSystemMemorySize, sensors.MaxFanRPM, sensors.TemperatureMax);
        D3DKMT_CLOSEADAPTER close{adapter.hAdapter};
        D3DKMTCloseAdapter(&close);
    }
}
