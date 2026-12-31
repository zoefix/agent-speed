import Metal
import QuartzCore

/// A layer tree drawn offscreen by `CARenderer`, as the render server draws it, for the preview files.
@MainActor
enum LayerSnapshot {
    /// `root`'s bounds are the image in pixels; the image's first row is the bottom of the tree. `start` runs once the
    /// tree is committed, so animations it adds begin there, and the frame is the one `delay` later.
    static func image(_ root: CALayer, after delay: CFTimeInterval = 0, start: () -> Void = {}) -> CGImage? {
        guard let device = OrbGPU.shared?.device, let queue = device.makeCommandQueue() else { return nil }
        let width = Int(root.bounds.width)
        let height = Int(root.bounds.height)
        let descriptor = MTLTextureDescriptor.texture2DDescriptor(pixelFormat: .bgra8Unorm, width: width, height: height,
                                                                  mipmapped: false)
        descriptor.usage = [.renderTarget, .shaderRead]
        descriptor.storageMode = .managed
        guard let texture = device.makeTexture(descriptor: descriptor) else { return nil }
        let renderer = CARenderer(mtlTexture: texture, options: [kCARendererMetalCommandQueue: queue])
        renderer.layer = root
        renderer.bounds = root.bounds
        CATransaction.flush()
        start()
        CATransaction.flush()
        renderer.beginFrame(atTime: CACurrentMediaTime() + delay, timeStamp: nil)
        renderer.addUpdate(renderer.bounds)
        renderer.render()
        renderer.endFrame()
        guard let commandBuffer = queue.makeCommandBuffer(), let blit = commandBuffer.makeBlitCommandEncoder() else { return nil }
        blit.synchronize(resource: texture)
        blit.endEncoding()
        commandBuffer.commit()
        commandBuffer.waitUntilCompleted()
        var bytes = [UInt8](repeating: 0, count: width * height * 4)
        texture.getBytes(&bytes, bytesPerRow: width * 4, from: MTLRegionMake2D(0, 0, width, height), mipmapLevel: 0)
        guard let space = CGColorSpace(name: CGColorSpace.sRGB),
              let context = CGContext(data: &bytes, width: width, height: height, bitsPerComponent: 8, bytesPerRow: width * 4,
                                      space: space, bitmapInfo: CGImageAlphaInfo.premultipliedFirst.rawValue
                                          | CGBitmapInfo.byteOrder32Little.rawValue)
        else { return nil }
        return context.makeImage()
    }
}
