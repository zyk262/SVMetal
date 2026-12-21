import CoreGraphics
import Dispatch
import Metal
import Foundation
import Darwin

func checkDisplay() {
    let id = CGMainDisplayID()
    guard let mode = CGDisplayCopyDisplayMode(id) else { fatalError("no display") }
    print(Date(), "points",mode.width,mode.height,"pixels",mode.pixelWidth,mode.pixelHeight,"online",CGDisplayIsOnline(id),"refresh",mode.refreshRate)
    fflush(stdout)
    guard (mode.refreshRate == 0 || abs(mode.refreshRate-60) < 0.1), mode.width == 1280, mode.height == 720, mode.pixelWidth == 1280, mode.pixelHeight == 720, CGDisplayIsOnline(id) != 0 else { exit(5) }
}
checkDisplay()
guard let d = MTLCreateSystemDefaultDevice(), let q = d.makeCommandQueue() else {fatalError("no Metal")}
print("Metal guest name (host backend verified separately)",d.name,"registryID",d.registryID)
let source = """
#include <metal_stdlib>
using namespace metal;
kernel void pixel(device uint *p [[buffer(0)]], uint x [[thread_position_in_grid]]) {
    p[x] = (x * 37u) ^ 0xff123456u;
}
"""
let l = try d.makeLibrary(source:source,options:nil)
let state = try d.makeComputePipelineState(function:l.makeFunction(name:"pixel")!)
let b = d.makeBuffer(length:256,options:.storageModeShared)!
memset(b.contents(),0,256)
let cmd = q.makeCommandBuffer()!
let enc = cmd.makeComputeCommandEncoder()!
enc.setComputePipelineState(state)
enc.setBuffer(b,offset:0,index:0)
enc.dispatchThreadgroups(MTLSize(width:64,height:1,depth:1),threadsPerThreadgroup:MTLSize(width:1,height:1,depth:1))
enc.endEncoding()
let completed = DispatchSemaphore(value: 0)
cmd.addCompletedHandler { _ in completed.signal() }
cmd.commit()
guard completed.wait(timeout: .now() + 5) == .success else { fatalError("Metal timeout") }
guard cmd.status == .completed else { fatalError("Metal failed \(String(describing:cmd.error))") }
for x in 0..<64 {
    guard b.contents().assumingMemoryBound(to:UInt32.self)[x] == ((UInt32(x)*37) ^ 0xff123456) else {fatalError("readback")}
}
print("Metal compute 64/64")
let begin = ProcessInfo.processInfo.systemUptime
repeat {
    checkDisplay()
    Thread.sleep(forTimeInterval:1)
} while ProcessInfo.processInfo.systemUptime-begin < (CommandLine.arguments.contains("--long") ? 1800.0 : 5.0)
checkDisplay()
print("display sampling completed; verify host logs separately")


