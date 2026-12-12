"""Low-frequency Win32 and NVIDIA counters, loaded only when sampled."""
import ctypes as c
from ctypes import wintypes as w
import os


class Memory(c.Structure):
    _fields_ = [('length', w.DWORD), ('load', w.DWORD)] + [
        (name, c.c_ulonglong) for name in ('total', 'free', 'page_total', 'page_free',
                                            'virtual_total', 'virtual_free', 'extended_free')]


def ram():
    if os.name != 'nt':
        return {}
    result = Memory()
    result.length = c.sizeof(result)
    if c.windll.kernel32.GlobalMemoryStatusEx(c.byref(result)):
        return dict(load=result.load, total=result.total, free=result.free)
    return {}


class GpuMemory(c.Structure):
    _fields_ = [(k, c.c_ulonglong) for k in ('total', 'free', 'used')]


class Utilization(c.Structure):
    _fields_ = [('gpu', c.c_uint), ('memory', c.c_uint)]


def nvml():
    global _nvml
    if '_nvml' not in globals():
        try:
            lib = c.CDLL('nvml.dll')
            _nvml = lib if lib.nvmlInit_v2() == 0 else None
        except (OSError, AttributeError):
            _nvml = None
    return _nvml


def gpu():
    lib = nvml()
    if not lib:
        return {}
    handle = c.c_void_p()
    if lib.nvmlDeviceGetHandleByIndex_v2(0, c.byref(handle)) != 0:
        return {}
    result = {}
    mem = GpuMemory()
    if lib.nvmlDeviceGetMemoryInfo(handle, c.byref(mem)) == 0:
        result.update(total=mem.total, used=mem.used)
    utilization = Utilization()
    if lib.nvmlDeviceGetUtilizationRates(handle, c.byref(utilization)) == 0:
        result['utilization'] = utilization.gpu
    for name, fn, args in (
        ('temperature', lib.nvmlDeviceGetTemperature, (0,)),
        ('power', lib.nvmlDeviceGetPowerUsage, ()),
    ):
        value = c.c_uint()
        if fn(handle, *args, c.byref(value)) == 0:
            result[name] = value.value
    return result


def release_gpu():
    lib=globals().pop('_nvml',None)
    if lib:
        import _ctypes
        lib.nvmlShutdown()
        _ctypes.FreeLibrary(lib._handle)


class BasicLimits(c.Structure):
    _fields_ = [
        ('process_time', c.c_longlong), ('job_time', c.c_longlong),
        ('flags', w.DWORD), ('min_ws', c.c_size_t), ('max_ws', c.c_size_t),
        ('processes', w.DWORD), ('affinity', c.c_size_t),
        ('priority', w.DWORD), ('scheduling', w.DWORD),
    ]


class ExtendedLimits(c.Structure):
    _fields_ = [('basic', BasicLimits), ('io', c.c_ulonglong * 6)] + [
        (name, c.c_size_t) for name in ('process_memory', 'job_memory', 'peak_process', 'peak_job')]


class Job:
    def __init__(self):
        self.handle = None
        if os.name != 'nt':
            return
        lib = c.WinDLL('kernel32', use_last_error=True)
        lib.CreateJobObjectW.argtypes = (c.c_void_p, w.LPCWSTR)
        lib.CreateJobObjectW.restype = w.HANDLE
        lib.SetInformationJobObject.argtypes = (w.HANDLE, c.c_int, c.c_void_p, w.DWORD)
        lib.AssignProcessToJobObject.argtypes = (w.HANDLE, w.HANDLE)
        lib.CloseHandle.argtypes = (w.HANDLE,)
        self.lib = lib
        self.handle = lib.CreateJobObjectW(None, None)
        if not self.handle:
            raise c.WinError(c.get_last_error())
        limits = ExtendedLimits()
        limits.basic.flags = 0x2000  # JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
        if not lib.SetInformationJobObject(self.handle, 9, c.byref(limits), c.sizeof(limits)):
            error = c.get_last_error()
            self.close()
            raise c.WinError(error)

    def assign(self, process):
        if self.handle and not self.lib.AssignProcessToJobObject(self.handle, int(process._handle)):
            raise c.WinError(c.get_last_error())

    def close(self):
        if self.handle:
            self.lib.CloseHandle(self.handle)
            self.handle = None
