// Same mark as src/MakeIcon.ps1, drawn at each Dock/Finder resolution.
import AppKit

let directory = URL(fileURLWithPath: CommandLine.arguments[1])
for points in [16, 32, 128, 256, 512] {
    for scale in [1, 2] {
        let width = points * scale
        let bitmap = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: width,
            pixelsHigh: width, bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true,
            isPlanar: false, colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0)!
        let ctx = NSGraphicsContext(bitmapImageRep: bitmap)!.cgContext
        ctx.translateBy(x: 0, y: CGFloat(width))
        ctx.scaleBy(x: CGFloat(width) / 80, y: -CGFloat(width) / 80)
        ctx.translateBy(x: 8, y: 8)
        let outline = CGPath(roundedRect: CGRect(x: 0, y: 0, width: 64, height: 64),
                             cornerWidth: 15, cornerHeight: 15, transform: nil)
        ctx.saveGState()
        ctx.setShadow(offset: CGSize(width: 0, height: -1), blur: CGFloat(width) / 36,
                      color: CGColor(gray: 0, alpha: 0.24))
        ctx.addPath(outline)
        ctx.fillPath()
        ctx.restoreGState()
        ctx.addPath(outline)
        ctx.clip()
        let blue = CGGradient(colorSpace: CGColorSpaceCreateDeviceRGB(),
            colorComponents: [0.094, 0.718, 0.980, 1, 0.157, 0.337, 0.929, 1],
            locations: [0, 1], count: 2)!
        ctx.drawLinearGradient(blue, start: .zero, end: CGPoint(x: 42, y: 64),
                               options: .drawsAfterEndLocation)
        ctx.setStrokeColor(CGColor(gray: 1, alpha: 1))
        ctx.setLineWidth(5)
        ctx.setLineCap(.round)
        ctx.setLineJoin(.round)
        ctx.move(to: CGPoint(x: 32, y: 14))
        ctx.addLine(to: CGPoint(x: 32, y: 38))
        ctx.move(to: CGPoint(x: 21, y: 28))
        ctx.addLine(to: CGPoint(x: 32, y: 39))
        ctx.addLine(to: CGPoint(x: 43, y: 28))
        ctx.move(to: CGPoint(x: 15, y: 40))
        ctx.addLine(to: CGPoint(x: 15, y: 44))
        ctx.addQuadCurve(to: CGPoint(x: 21, y: 50), control: CGPoint(x: 15, y: 50))
        ctx.addLine(to: CGPoint(x: 43, y: 50))
        ctx.addQuadCurve(to: CGPoint(x: 49, y: 44), control: CGPoint(x: 49, y: 50))
        ctx.addLine(to: CGPoint(x: 49, y: 40))
        ctx.strokePath()
        let suffix = scale == 2 ? "@2x" : ""
        let file = directory.appendingPathComponent("icon_\(points)x\(points)\(suffix).png")
        try bitmap.representation(using: .png, properties: [:])!.write(to: file)
    }
}
