import AppKit
import ApplicationServices
import CoreGraphics
import Foundation
import ImageIO
import UniformTypeIdentifiers

/// Developer command: `TricksterQuestSender --snap-baseline "Rookie G" --out <dir> [--pictures <dir>]`
/// (run it with `./snap-baseline.sh`).
///
/// You decide what gets snapped (works while the game window has focus):
/// - F9  = snap the dialog page on screen now (wait until its text is fully drawn)
/// - F8  = undo the last snap
/// - F10 = done → `<out>/<name>.json` (same format the Windows app embeds) + PNGs of every page
/// Ctrl+C in the Terminal also finishes. Snapping the same page twice in a row is ignored.
@MainActor
enum BaselineSnapper {
    private static var stopRequested = false

    static func runFromCommandLine(_ args: [String]) -> Never {
        func value(after flag: String) -> String? {
            guard let i = args.firstIndex(of: flag), i + 1 < args.count else { return nil }
            return args[i + 1]
        }
        let name = value(after: "--snap-baseline") ?? "Rookie G"
        let out = URL(fileURLWithPath: value(after: "--out") ?? "windows/TricksterQuestSender.Core/Baselines")
        let pictures = URL(fileURLWithPath: value(after: "--pictures") ?? "baseline-snaps")

        _ = NSApplication.shared
        // .accessory + NSApp.run(): a real AppKit event loop (no Dock icon), which global key
        // monitors need — a bare RunLoop never delivers them.
        NSApp.setActivationPolicy(.accessory)

        signal(SIGINT, SIG_IGN)
        let sigint = DispatchSource.makeSignalSource(signal: SIGINT, queue: .main)
        sigint.setEventHandler { MainActor.assumeIsolated { stopRequested = true } }
        sigint.resume()

        Task { @MainActor in
            let code = await run(name: name, out: out, pictures: pictures)
            _ = sigint
            exit(code)
        }
        NSApp.run()
        exit(0)
    }

    // MARK: - State

    private struct Snap {
        let text: String
        let hash: Data
        let image: CGImage
        let crop: CGRect
        let area: CGRect
        let floor: Int?
    }

    private static var target: ScreenReader.CaptureTarget?
    private static var snaps: [Snap] = []
    private static var busy = false
    private static var done = false

    private enum Key {
        static let f8: UInt16 = 100, f9: UInt16 = 101, f10: UInt16 = 109
    }

    private static func say(_ s: String) {
        FileHandle.standardOutput.write((s + "\n").data(using: .utf8)!)
    }

    // MARK: - Run

    private static func run(name: String, out: URL, pictures: URL) async -> Int32 {
        guard ScreenReader.hasScreenPermission else {
            ScreenReader.requestScreenPermission()
            say("❌ ยังไม่มีสิทธิ์ Screen Recording — อนุญาตให้ Terminal ใน System Settings → Privacy & Security → Screen Recording แล้วรันใหม่")
            return 1
        }
        let trusted = AXIsProcessTrustedWithOptions(["AXTrustedCheckOptionPrompt": true] as CFDictionary)
        if !trusted {
            say("❌ ต้องการสิทธิ์ Accessibility เพื่อรับปุ่ม F9/F8/F10 ระหว่างอยู่ในเกม — อนุญาตให้ Terminal ใน System Settings → Privacy & Security → Accessibility แล้วรันใหม่")
            return 1
        }

        let mouse = CGEvent(source: nil)?.location ?? .zero
        guard let found = try? await ScreenReader.captureTarget(near: mouse) else {
            say("❌ จับภาพหน้าจอไม่ได้")
            return 1
        }
        target = found

        let monitor = NSEvent.addGlobalMonitorForEvents(matching: [.keyDown]) { event in
            MainActor.assumeIsolated { handle(event) }
        }
        listenToTerminal()

        say("📸 เก็บภาพตั้งต้น “\(name)” (ซูมเบราว์เซอร์ 100%)")
        say("   ในเกม: เปิดบทสนทนา → รอข้อความขึ้นครบ → กด F9 เพื่อ snap → กด 1 ไปหน้าถัดไป → F9 … จนหน้าสุดท้าย")
        say("   F8 = ลบภาพล่าสุด · F10 = เสร็จแล้วบันทึก (หรือ Ctrl+C)")
        say("   (MacBook: กด fn ค้างพร้อมปุ่ม F ถ้าปุ่ม F เป็นปุ่มเสียง/แสง)")
        say("   ถ้า F9 ไม่ติด: กด Enter ใน Terminal นี้ = snap · พิมพ์ u + Enter = ลบล่าสุด · q + Enter = เสร็จ")

        while !stopRequested && !done {
            try? await Task.sleep(nanoseconds: 100_000_000)
        }
        while busy { try? await Task.sleep(nanoseconds: 100_000_000) } // let a snap in progress finish
        if let monitor { NSEvent.removeMonitor(monitor) }

        let pages = snaps
        guard !pages.isEmpty else {
            say("❌ ยังไม่ได้ snap เลย — กด F9 ตอนบทสนทนาขึ้นอยู่บนจอ")
            return 1
        }

        // Floor: the number most pages agree on (read inside the dialog only).
        let floors = pages.compactMap(\.floor)
        let floor = Dictionary(grouping: floors, by: { $0 }).max { $0.value.count < $1.value.count }?.key ?? 0

        let slug = slugify(name)
        let pictureDir = pictures.appendingPathComponent("\(slug)-\(DateFormatter.snapStamp.string(from: Date()))")
        try? FileManager.default.createDirectory(at: pictureDir, withIntermediateDirectories: true)
        say("")
        say("หน้าที่ได้ (\(pages.count) หน้า, ชั้น \(floor)):")
        for (i, p) in pages.enumerated() {
            let n = String(format: "%02d", i + 1)
            savePNG(p.image, to: pictureDir.appendingPathComponent("\(n)-full.png"))
            if let part = p.image.cropping(to: p.crop.integral) {
                savePNG(part, to: pictureDir.appendingPathComponent("\(n)-page.png"))
            }
            let lastNote = i == pages.count - 1 ? "   ← หน้าสุดท้าย" : ""
            say("   \(i + 1). \(p.text)\(lastNote)")
        }

        let first = pages[0].image
        let file = SnapshotFile(sets: [SnapshotSet(
            npc: name, floor: floor, screen: "\(Int(pages[0].area.width))x\(Int(pages[0].area.height))",
            scale: Double(first.width) / Double(pages[0].area.width),
            capturedAt: DateFormatter.snapReadable.string(from: Date()), appVersion: "mac-snap",
            pages: pages.map { SnapshotPage(text: $0.text, hash: $0.hash.base64EncodedString()) })])
        do {
            try FileManager.default.createDirectory(at: out, withIntermediateDirectories: true)
            let encoder = JSONEncoder()
            encoder.outputFormatting = [.prettyPrinted, .sortedKeys, .withoutEscapingSlashes]
            let json = out.appendingPathComponent("\(slug).json")
            try encoder.encode(file).write(to: json)
            say("✅ บันทึก → \(json.path)")
            say("   ภาพไว้ตรวจ → \(pictureDir.path)")
            return 0
        } catch {
            say("❌ บันทึกไม่ได้: \(error.localizedDescription)")
            return 1
        }
    }

    // MARK: - Events

    private static func handle(_ event: NSEvent) {
        guard !event.isARepeat else { return }
        switch event.keyCode {
        case Key.f9: snapNow()
        case Key.f8: undo()
        case Key.f10: done = true
        default: break
        }
    }

    /// Fallback controls typed into the Terminal: Enter = snap, "u" = undo, "q" = done.
    private static func listenToTerminal() {
        FileHandle.standardInput.readabilityHandler = { handle in
            let data = handle.availableData
            guard !data.isEmpty, let text = String(data: data, encoding: .utf8) else { return }
            DispatchQueue.main.async {
                MainActor.assumeIsolated {
                    for line in text.split(separator: "\n", omittingEmptySubsequences: false).dropLast() {
                        switch line.trimmingCharacters(in: .whitespaces).lowercased() {
                        case "": snapNow()
                        case "u": undo()
                        case "q": done = true
                        default: say("   ? Enter = snap · u = ลบล่าสุด · q = เสร็จ")
                        }
                    }
                }
            }
        }
    }

    private static func snapNow() {
            guard !busy, let target else { return }
            busy = true
            say("   … snap")
            Task { @MainActor in
                defer { busy = false }
                guard let frame = try? await ScreenReader.captureFrame(target) else {
                    say("   ⚠️ จับภาพไม่ได้ ลอง F9 อีกครั้ง")
                    return
                }
                guard let snap = await Task.detached(priority: .userInitiated, operation: { await analyse([frame]) }).value else {
                    say("   ⚠️ ไม่เห็นบรรทัด [1] บนจอ — ยังไม่ได้ snap (บทสนทนาเปิดอยู่ไหม?)")
                    return
                }
                if let last = snaps.last, ImageFingerprint.distance(snap.hash, last.hash) <= 0.2 {
                    say("   · หน้าเดียวกับภาพล่าสุด — ข้าม (กด 1 ไปหน้าถัดไปก่อน)")
                    return
                }
                snaps.append(snap)
                let floorNote = snap.floor.map { "  [ชั้น \($0)]" } ?? ""
                say("   ✓ หน้า \(snaps.count): \(snap.text)\(floorNote)")
            }
    }

    private static func undo() {
        guard !busy, let removed = snaps.popLast() else { return }
        say("   ↶ ลบหน้า \(snaps.count + 1): \(removed.text)")
    }

    /// The first frame that shows the "[1]" line: the dialog page to snap.
    nonisolated private static func analyse(_ candidates: [(image: CGImage, bounds: CGRect)]) async -> Snap? {
        for frame in candidates {
            guard let hits = try? await ScreenReader.recognizeText(in: frame.image, bounds: frame.bounds),
                  let option = ScreenReader.findDialogOption(key: "1", in: hits) else { continue }
            let shot = ScreenText(hits: hits, image: frame.image, area: frame.bounds)
            let crop = shot.pixelRect(for: ScreenReader.pageRect(around: option.rect))
            guard let hash = ImageFingerprint.make(frame.image, crop: crop) else { continue }
            // Floor: only text inside the dialog (not chat lines or inventory elsewhere on screen).
            let dialog = option.rect.insetBy(dx: -120, dy: -220)
            let floor = findFloor(in: hits.filter { dialog.contains($0.center) })
            return Snap(text: option.text, hash: hash, image: frame.image, crop: crop, area: frame.bounds, floor: floor)
        }
        return nil
    }

    // MARK: - Helpers

    /// Same rule as the Windows app: "Chaos Integer.62Byte" (OCR-tolerant) → 62.
    nonisolated private static func findFloor(in hits: [TextHit]) -> Int? {
        let pattern = #"chaos\s*[il1|]\s*n\s*t\s*e\s*g\s*e\s*r\s*[.,·:]?\s*([0-9]+)\s*b\s*y\s*t\s*e"#
        guard let regex = try? NSRegularExpression(pattern: pattern, options: .caseInsensitive) else { return nil }
        for hit in hits {
            let range = NSRange(hit.text.startIndex..., in: hit.text)
            if let m = regex.firstMatch(in: hit.text, range: range), let r = Range(m.range(at: 1), in: hit.text) {
                return Int(hit.text[r])
            }
        }
        return nil
    }

    private static func slugify(_ s: String) -> String {
        let lowered = s.lowercased().map { $0.isLetter || $0.isNumber ? $0 : "-" }
        return String(lowered).split(separator: "-").joined(separator: "-")
    }

    private static func savePNG(_ image: CGImage, to url: URL) {
        guard let dest = CGImageDestinationCreateWithURL(url as CFURL, UTType.png.identifier as CFString, 1, nil) else { return }
        CGImageDestinationAddImage(dest, image, nil)
        CGImageDestinationFinalize(dest)
    }
}

// Same JSON shape as TricksterQuestSender.Core.BaselineFile (camelCase).
private struct SnapshotFile: Encodable {
    var version = 1
    var sets: [SnapshotSet]
}

private struct SnapshotSet: Encodable {
    var npc: String
    var floor: Int
    var screen: String
    var scale: Double
    var capturedAt: String
    var appVersion: String
    var pages: [SnapshotPage]
}

private struct SnapshotPage: Encodable {
    var text: String
    var hash: String
}

private extension DateFormatter {
    static let snapStamp: DateFormatter = {
        let f = DateFormatter()
        f.calendar = Calendar(identifier: .gregorian) // not the Buddhist year (2569) of a Thai Mac
        f.locale = Locale(identifier: "en_US_POSIX")
        f.dateFormat = "yyyyMMdd-HHmmss"
        return f
    }()
    static let snapReadable: DateFormatter = {
        let f = DateFormatter()
        f.calendar = Calendar(identifier: .gregorian) // not the Buddhist year (2569) of a Thai Mac
        f.locale = Locale(identifier: "en_US_POSIX")
        f.dateFormat = "yyyy-MM-dd HH:mm:ss"
        return f
    }()
}
