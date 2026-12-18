import AgentSpeedCharacter
import AgentSpeedCore
import CoreGraphics
import Foundation
import ImageIO

/// A still of a character for a card (SHARE 4): the idle rig at rest (CHARACTERS 3, every parameter at its default),
/// composed at the rig's full resolution and cropped to the figure. Falls back to the pack's 512 × 640 preview when
/// the rig is missing or a part does not sit on the atlas by a plain offset.
enum ShareCharacterStill {
    /// Rendered portraits by pack id and version; a card switching back and forth never composes twice.
    @MainActor private static var cache: [String: CGImage] = [:]

    @MainActor
    static func image(for character: InstalledCharacter) -> CGImage? {
        let key = "\(character.id)#\(character.manifest.packVersion)"
        if let cached = cache[key] { return cached }
        let image = compose(character) ?? load(character.previewURL).flatMap(cropToContent)
        if let image { cache[key] = image }
        return image
    }

    static func compose(_ character: InstalledCharacter) -> CGImage? {
        let folder = character.poseFolder(for: .idle)
        guard let data = try? Data(contentsOf: folder.appendingPathComponent("rig.json")),
              let document = try? RigDocument.decode(data), let rig = try? CharacterRig(document),
              let atlas = load(folder.appendingPathComponent(rig.atlasFile)) else { return nil }
        return compose(rig, atlas: atlas)
    }

    static func compose(_ rig: CharacterRig, atlas: CGImage) -> CGImage? {
        let width = Int(rig.canvas.width), height = Int(rig.canvas.height)
        guard width > 0, height > 0, width <= 4096, height <= 4096,
              let context = CGContext(data: nil, width: width, height: height, bitsPerComponent: 8, bytesPerRow: 0,
                                      space: CGColorSpace(name: CGColorSpace.sRGB)!,
                                      bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else { return nil }
        context.interpolationQuality = .high
        let values = rig.defaults()
        var world: [Affine2] = []
        rig.worldTransforms(values, into: &world)
        var opacities: [Double] = []
        rig.opacities(values, into: &opacities)
        let canvasHeight = CGFloat(height)
        let atlasWidth = CGFloat(atlas.width), atlasHeight = CGFloat(atlas.height)
        var skinned: [Double] = []
        for (index, part) in rig.parts.enumerated() where opacities[index] >= 0.002 {
            rig.skin(part: index, world: world, into: &skinned)
            guard let offset = Self.offset(skinned, uv: part.uv) else { return nil }
            let path = CGMutablePath()
            for t in stride(from: 0, to: part.triangles.count, by: 3) {
                let points = (0..<3).map { k -> CGPoint in
                    let v = Int(part.triangles[t + k])
                    return CGPoint(x: skinned[2 * v], y: canvasHeight - skinned[2 * v + 1])
                }
                path.addLines(between: points)
                path.closeSubpath()
            }
            context.saveGState()
            context.addPath(path)
            context.clip()
            context.setAlpha(CGFloat(min(opacities[index], 1)))
            // Atlas pixel (u, v), top-left origin, lands on canvas (u + dx, v + dy).
            let rect = CGRect(x: offset.x, y: canvasHeight - offset.y - atlasHeight, width: atlasWidth, height: atlasHeight)
            context.draw(atlas, in: rect)
            context.restoreGState()
        }
        return context.makeImage().flatMap(cropToContent)
    }

    /// The single offset from atlas to canvas of a part at rest; nil when its vertices do not keep the atlas layout.
    static func offset(_ vertices: [Double], uv: [Double]) -> CGPoint? {
        guard vertices.count == uv.count, vertices.count >= 2 else { return nil }
        let dx = vertices[0] - uv[0], dy = vertices[1] - uv[1]
        for i in stride(from: 0, to: vertices.count, by: 2)
        where abs(vertices[i] - uv[i] - dx) > 0.75 || abs(vertices[i + 1] - uv[i + 1] - dy) > 0.75 {
            return nil
        }
        return CGPoint(x: dx, y: dy)
    }

    /// The image cut to its visible pixels, so the card can place the figure by its own bounds.
    static func cropToContent(_ image: CGImage) -> CGImage? {
        let width = image.width, height = image.height
        guard let context = CGContext(data: nil, width: width, height: height, bitsPerComponent: 8, bytesPerRow: width * 4,
                                      space: CGColorSpace(name: CGColorSpace.sRGB)!,
                                      bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue),
              let data = context.data else { return nil }
        context.draw(image, in: CGRect(x: 0, y: 0, width: width, height: height))
        let pixels = data.bindMemory(to: UInt8.self, capacity: width * height * 4)
        var minX = width, minY = height, maxX = -1, maxY = -1
        for y in 0..<height {
            let row = y * width * 4
            for x in 0..<width where pixels[row + x * 4 + 3] > 8 {
                minX = min(minX, x)
                maxX = max(maxX, x)
                minY = min(minY, y)
                maxY = max(maxY, y)
            }
        }
        guard maxX >= minX, maxY >= minY else { return nil }
        return image.cropping(to: CGRect(x: minX, y: minY, width: maxX - minX + 1, height: maxY - minY + 1))
    }

    private static func load(_ url: URL) -> CGImage? {
        guard let source = CGImageSourceCreateWithURL(url as CFURL, nil) else { return nil }
        return CGImageSourceCreateImageAtIndex(source, 0, [kCGImageSourceShouldCache: true] as CFDictionary)
    }
}
