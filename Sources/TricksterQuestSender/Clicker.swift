import Foundation
import CoreGraphics
import ApplicationServices

/// Posts real mouse clicks / key presses. Does not touch the game itself.
enum Clicker {
    /// Current mouse position in global screen coordinates (top-left origin).
    static var currentLocation: CGPoint {
        CGEvent(source: nil)?.location ?? .zero
    }

    static func click(at point: CGPoint, count: Int = 1) async {
        let source = CGEventSource(stateID: .hidSystemState)
        CGEvent(mouseEventSource: source, mouseType: .mouseMoved,
                mouseCursorPosition: point, mouseButton: .left)?.post(tap: .cghidEventTap)
        try? await Task.sleep(nanoseconds: 40_000_000)
        for clickNumber in 1...count {
            guard !Task.isCancelled else { return }
            let down = CGEvent(mouseEventSource: source, mouseType: .leftMouseDown,
                               mouseCursorPosition: point, mouseButton: .left)
            down?.setIntegerValueField(.mouseEventClickState, value: Int64(clickNumber))
            down?.post(tap: .cghidEventTap)
            try? await Task.sleep(nanoseconds: 60_000_000)
            let up = CGEvent(mouseEventSource: source, mouseType: .leftMouseUp,
                             mouseCursorPosition: point, mouseButton: .left)
            up?.setIntegerValueField(.mouseEventClickState, value: Int64(clickNumber))
            up?.post(tap: .cghidEventTap)
            if clickNumber < count { try? await Task.sleep(nanoseconds: 60_000_000) }
        }
    }

    static func press(keyCode: CGKeyCode) async {
        let source = CGEventSource(stateID: .hidSystemState)
        CGEvent(keyboardEventSource: source, virtualKey: keyCode, keyDown: true)?.post(tap: .cghidEventTap)
        try? await Task.sleep(nanoseconds: 50_000_000)
        CGEvent(keyboardEventSource: source, virtualKey: keyCode, keyDown: false)?.post(tap: .cghidEventTap)
    }

    static var isTrusted: Bool { AXIsProcessTrusted() }

    static func requestTrust() {
        let key = kAXTrustedCheckOptionPrompt.takeUnretainedValue() as String
        _ = AXIsProcessTrustedWithOptions([key: true] as CFDictionary)
    }
}
