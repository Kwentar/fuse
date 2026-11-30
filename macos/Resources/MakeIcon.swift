import AppKit
let output = CommandLine.arguments[1]
let image = NSImage(size: NSSize(width: 1024, height: 1024))
for pixels in [16,32,64,128,256,512,1024] {
    let rep = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: pixels, pixelsHigh: pixels, bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0)!
    rep.size = NSSize(width:1024,height:1024)
    NSGraphicsContext.saveGraphicsState()
    NSGraphicsContext.current = NSGraphicsContext(bitmapImageRep:rep)
    let rect=NSRect(x:64,y:64,width:896,height:896)
    let shape=NSBezierPath(roundedRect:rect,xRadius:204,yRadius:204)
    let graphite=NSColor(srgbRed:0.075,green:0.070,blue:0.085,alpha:1)
    let graphiteLight=NSColor(srgbRed:0.18,green:0.16,blue:0.17,alpha:1)
    NSGradient(starting:graphiteLight,ending:graphite)!.draw(in:shape,angle:135)
    let orange=NSColor(srgbRed:1.00,green:0.42,blue:0.10,alpha:1)
    let amber=NSColor(srgbRed:1.00,green:0.67,blue:0.28,alpha:1)
    let ring=NSBezierPath(ovalIn:NSRect(x:194,y:194,width:636,height:636))
    ring.lineWidth=28
    NSGradient(starting:amber,ending:orange)!.draw(in:NSBezierPath(ovalIn:NSRect(x:236,y:236,width:552,height:552)),angle:315)
    NSColor(srgbRed:0.09,green:0.08,blue:0.09,alpha:1).setFill()
    NSBezierPath(ovalIn:NSRect(x:260,y:260,width:504,height:504)).fill()
    if let symbol=NSImage(systemSymbolName:"dot.radiowaves.left.and.right",accessibilityDescription:nil) {
        let config=NSImage.SymbolConfiguration(pointSize:390,weight:.semibold).applying(.init(paletteColors:[amber]))
        symbol.withSymbolConfiguration(config)?.draw(in:NSRect(x:222,y:338,width:580,height:348))
    }
    orange.withAlphaComponent(0.35).setStroke()
    ring.stroke()
    NSGraphicsContext.restoreGraphicsState()
    image.addRepresentation(rep)
}
let iconset=URL(fileURLWithPath:output).deletingLastPathComponent().appendingPathComponent("AppIcon.iconset")
try FileManager.default.createDirectory(at:iconset,withIntermediateDirectories:true)
for size in [16,32,128,256,512] {
    for scale in [1,2] {
        let pixels=size*scale
        let rep=image.representations.compactMap{$0 as? NSBitmapImageRep}.first{$0.pixelsWide==pixels}!
        try rep.representation(using:.png,properties:[:])!.write(to:iconset.appendingPathComponent("icon_\(size)x\(size)\(scale==2 ? "@2x" : "").png"))
    }
}
let process=Process();process.executableURL=URL(fileURLWithPath:"/usr/bin/iconutil");process.arguments=["-c","icns",iconset.path,"-o",output];try process.run();process.waitUntilExit()
guard process.terminationStatus==0 else { fatalError("iconutil failed") }
try FileManager.default.removeItem(at:iconset)
