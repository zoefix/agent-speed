import Darwin
import Foundation

/// Reads the machine-wide counters of METRICS 12 (nothing per process). Each read may fail on its own: nil is an
/// unknown value for that second.
public protocol SystemUsageReading: AnyObject {
    func cpuTicks() -> CPUTicks?
    func memory() -> MemoryUsage?
    /// The logical processors (`hw.logicalcpu`), for the dashboard's caption.
    func logicalProcessors() -> Int
}

/// macOS: `host_statistics(HOST_CPU_LOAD_INFO)`, `host_statistics64(HOST_VM_INFO64)` with `host_page_size` and
/// `hw.memsize`, `hw.logicalcpu` (METRICS 12.2, 12.3). Holds one send right to the host port for its lifetime.
public final class MachSystemUsageReader: SystemUsageReading {
    private let host: mach_port_t
    private var memsize: UInt64?
    private var pageSize: UInt64?

    public init() {
        host = mach_host_self()
    }

    deinit {
        mach_port_deallocate(mach_task_self_, host)
    }

    public func cpuTicks() -> CPUTicks? {
        var info = host_cpu_load_info_data_t()
        var count = mach_msg_type_number_t(MemoryLayout<host_cpu_load_info_data_t>.size / MemoryLayout<integer_t>.size)
        let result = withUnsafeMutablePointer(to: &info) { pointer in
            pointer.withMemoryRebound(to: integer_t.self, capacity: Int(count)) {
                host_statistics(host, HOST_CPU_LOAD_INFO, $0, &count)
            }
        }
        guard result == KERN_SUCCESS else { return nil }
        let ticks = info.cpu_ticks
        return CPUTicks(user: ticks.0, system: ticks.1, idle: ticks.2, nice: ticks.3)
    }

    public func memory() -> MemoryUsage? {
        guard let memsize = memsize ?? Self.sysctl64("hw.memsize"), let pageSize = pageSize ?? readPageSize() else {
            return nil
        }
        self.memsize = memsize
        self.pageSize = pageSize
        var stats = vm_statistics64_data_t()
        var count = mach_msg_type_number_t(MemoryLayout<vm_statistics64_data_t>.size / MemoryLayout<integer_t>.size)
        let result = withUnsafeMutablePointer(to: &stats) { pointer in
            pointer.withMemoryRebound(to: integer_t.self, capacity: Int(count)) {
                host_statistics64(host, HOST_VM_INFO64, $0, &count)
            }
        }
        guard result == KERN_SUCCESS else { return nil }
        return MachMemoryCounters(memsize: memsize, pageSize: pageSize, internalPages: UInt64(stats.internal_page_count),
                                  purgeablePages: UInt64(stats.purgeable_count), wiredPages: UInt64(stats.wire_count),
                                  compressorPages: UInt64(stats.compressor_page_count)).usage
    }

    public func logicalProcessors() -> Int {
        var value: Int32 = 0
        var size = MemoryLayout<Int32>.size
        guard sysctlbyname("hw.logicalcpu", &value, &size, nil, 0) == 0, value > 0 else {
            return ProcessInfo.processInfo.processorCount
        }
        return Int(value)
    }

    private func readPageSize() -> UInt64? {
        var size: vm_size_t = 0
        guard host_page_size(host, &size) == KERN_SUCCESS, size > 0 else { return nil }
        return UInt64(size)
    }

    private static func sysctl64(_ name: String) -> UInt64? {
        var value: UInt64 = 0
        var size = MemoryLayout<UInt64>.size
        guard sysctlbyname(name, &value, &size, nil, 0) == 0, value > 0 else { return nil }
        return value
    }
}
