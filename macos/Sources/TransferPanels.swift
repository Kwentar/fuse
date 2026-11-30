import SwiftUI
import AppKit
import AVFoundation
import ImageIO

@MainActor
final class ThumbnailStore {
    static let shared = ThumbnailStore()
    private let cache = NSCache<NSString, NSImage>()
    private var inFlight: [String: Task<NSImage?, Never>] = [:]
    private init() {
        cache.countLimit = 256
        cache.totalCostLimit = 64 * 1024 * 1024
    }
    func image(for transfer: Transfer, size: CGFloat) async -> NSImage? {
        guard let path = transfer.localPath else { return nil }
        let key = "\(path)#\(Int(size))"
        let cacheKey = key as NSString
        if let cached = cache.object(forKey: cacheKey) { return cached }
        if let task = inFlight[key] { return await task.value }
        let task: Task<NSImage?, Never> = Task.detached(priority: .utility) {
            guard FileManager.default.fileExists(atPath: path),
                  let image = FileThumbnail.generateThumbnail(url: URL(fileURLWithPath: path), size: size) else { return nil }
            return NSImage(cgImage: image, size: NSSize(width: size, height: size))
        }
        inFlight[key] = task
        let generated = await task.value
        inFlight.removeValue(forKey: key)
        if let generated {
            cache.setObject(generated, forKey: cacheKey, cost: Int(size * size * 4))
        }
        return generated
    }
}

struct FileThumbnail: View {
    let transfer: Transfer
    let size: CGFloat
    @State private var image: NSImage?

    var body: some View {
        ZStack {
            if let image {
                Image(nsImage: image).resizable().aspectRatio(contentMode: .fill)
            } else {
                Image(systemName: iconName).font(.system(size: size * 0.4, weight: .medium)).foregroundStyle(.orange)
            }
        }
        .frame(width: size, height: size)
        .background(Color.orange.opacity(0.08))
        .clipShape(RoundedRectangle(cornerRadius: size * 0.2))
        .overlay(RoundedRectangle(cornerRadius: size * 0.2).strokeBorder(.quaternary, lineWidth: 1))
        .accessibilityHidden(true)
        .task(id: transfer.localPath) { await loadThumbnail() }
    }

    private var iconName: String {
        switch URL(fileURLWithPath: transfer.name).pathExtension.lowercased() {
        case "jpg", "jpeg", "png", "gif", "heic", "webp", "tif", "tiff": return "photo"
        case "mov", "mp4", "m4v", "avi", "mkv", "webm": return "video"
        case "mp3", "wav", "aac", "flac", "m4a", "ogg": return "waveform"
        case "zip", "tar", "gz", "7z", "rar": return "archivebox"
        case "pdf": return "doc.richtext"
        case "txt", "md", "json", "xml", "csv", "log": return "doc.text"
        default: return "doc"
        }
    }

    private func loadThumbnail() async {
        image = nil
        guard transfer.localPath != nil else { return }
        let generated = await ThumbnailStore.shared.image(for: transfer, size: size)
        guard let generated, !Task.isCancelled else { return }
        image = generated
    }

    nonisolated static func generateThumbnail(url: URL, size: CGFloat) -> CGImage? {
        let ext = url.pathExtension.lowercased()
        let pixelSize = max(128, size * 2)
        if ["jpg", "jpeg", "png", "gif", "heic", "webp", "tif", "tiff", "bmp"].contains(ext) {
            guard let source = CGImageSourceCreateWithURL(url as CFURL, nil) else { return nil }
            let options: [CFString: Any] = [
                kCGImageSourceCreateThumbnailFromImageAlways: true,
                kCGImageSourceCreateThumbnailWithTransform: true,
                kCGImageSourceThumbnailMaxPixelSize: pixelSize
            ]
            return CGImageSourceCreateThumbnailAtIndex(source, 0, options as CFDictionary)
        }
        if ["mov", "mp4", "m4v", "avi", "mkv", "webm"].contains(ext) {
            let generator = AVAssetImageGenerator(asset: AVAsset(url: url))
            generator.appliesPreferredTrackTransform = true
            generator.maximumSize = CGSize(width: pixelSize, height: pixelSize)
            generator.requestedTimeToleranceBefore = .zero
            generator.requestedTimeToleranceAfter = .zero
            return try? generator.copyCGImage(at: .zero, actualTime: nil)
        }
        return nil
    }
}

struct SidebarTransfersPanel: View {
    @EnvironmentObject var model: AppModel
    private var transfers: [Transfer] { Array(Display.latestFirst(model.transfers).prefix(3)) }
    private var active: [Transfer] { model.transfers.filter { !$0.terminal } }

    var body: some View {
        VStack(spacing: 0) {
            HStack {
                Text("Файлы").font(.system(size: 11, weight: .semibold)).foregroundStyle(Color.primary.opacity(0.7))
                Spacer()
                if !model.transfers.isEmpty {
                    Button("Все") { model.showAllTransfers = true }.font(.caption).buttonStyle(.plain).foregroundStyle(.orange)
                }
            }.padding(.horizontal, 16).padding(.top, 12).padding(.bottom, 8)
            let batch = TransferBatchSummary(active)
            if active.count > 1 {
                HStack(spacing: 8) {
                    ProgressView(value: batch.fraction).progressViewStyle(.linear)
                    Text("\(Int(batch.fraction * 100)) %").font(.caption.monospacedDigit())
                }.padding(.horizontal, 16).padding(.bottom, 8)
            }
            if transfers.isEmpty {
                Text("Здесь появятся последние файлы")
                    .font(.caption).foregroundStyle(Color.primary.opacity(0.55))
                    .padding(.horizontal, 16).padding(.bottom, 12)
            } else {
                ForEach(transfers) { transfer in
                    Button {
                        if transfer.finished { model.revealFile(transfer) } else { model.showAllTransfers = true }
                    } label: {
                        HStack(spacing: 9) {
                            FileThumbnail(transfer: transfer, size: 34)
                            VStack(alignment: .leading, spacing: 3) {
                                Text(transfer.name).font(.system(size: 12, weight: .medium)).lineLimit(1)
                                if transfer.finished {
                                    Text("\(Display.bytes(transfer.size)) · \(Display.time(transfer.completedAt ?? transfer.time))")
                                        .font(.system(size: 10)).foregroundStyle(Color.primary.opacity(0.6)).lineLimit(1)
                                } else {
                                    HStack(spacing: 6) {
                                        ProgressView(value: transfer.liveFraction).progressViewStyle(.linear)
                                        Text("\(Int(transfer.liveFraction * 100)) %").font(.system(size: 10).monospacedDigit())
                                    }
                                }
                            }
                            Spacer(minLength: 0)
                        }.padding(.horizontal, 12).padding(.vertical, 5).contentShape(Rectangle())
                    }.buttonStyle(.plain)
                }
            }
            Spacer(minLength: 0)
        }.frame(height: 210).background(Color.primary.opacity(0.025))
    }
}

struct RelayComposerView: View {
    @EnvironmentObject var model: AppModel
    @Environment(\.dismiss) private var dismiss
    @State private var selected = Set<String>()

    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            HStack {
                Label("Отправить relay", systemImage: "server.rack").font(.title2.weight(.semibold))
                Spacer()
                Button("Отмена") { dismiss() }.keyboardShortcut(.cancelAction)
            }
            Text("Выберите публичные адреса для текущего контакта. SSH-пароли и приватные ключи не включаются.")
                .font(.callout).foregroundStyle(Color.primary.opacity(0.65))
            if model.relays.isEmpty {
                ContentUnavailableView("Нет сохранённых relay", systemImage: "server.rack", description: Text("Сначала добавьте relay через кнопку на панели инструментов."))
            } else {
                HStack {
                    Text("Выбрано: \(selected.count)").font(.caption).foregroundStyle(.secondary)
                    Spacer()
                    Button(selected.count == model.relays.count ? "Снять выбор" : "Выбрать все") {
                        selected = selected.count == model.relays.count ? [] : Set(model.relays)
                    }
                }
                List {
                    ForEach(model.relays, id: \.self) { relay in
                        Button { toggle(relay) } label: {
                            HStack(spacing: 10) {
                                Image(systemName: selected.contains(relay) ? "checkmark.circle.fill" : "circle")
                                    .foregroundStyle(selected.contains(relay) ? .orange : .secondary)
                                Text(relay).font(.system(size: 11, design: .monospaced)).textSelection(.enabled)
                                    .fixedSize(horizontal: false, vertical: true)
                            }.contentShape(Rectangle())
                        }.buttonStyle(.plain)
                    }
                }.listStyle(.inset)
            }
            HStack {
                Spacer()
                Button("Отправить все") {
                    let addresses = model.relays.filter { selected.contains($0) }
                    Task {
                        await model.send(RelayShare.message(addresses))
                        model.notice = "Выбранные relay отправлены"
                        dismiss()
                    }
                }.buttonStyle(.borderedProminent).keyboardShortcut(.defaultAction)
                    .disabled(selected.isEmpty || model.selectedID == nil || !model.ready)
            }
        }.padding(24).frame(width: 600, height: 460)
    }
    private func toggle(_ relay: String) {
        if selected.contains(relay) { selected.remove(relay) } else { selected.insert(relay) }
    }
}
