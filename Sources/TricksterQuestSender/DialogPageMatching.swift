import Foundation

enum DialogPageMatching {
    static func isOptionLine(_ line: String) -> Bool {
        line.range(of: #"^\s*[\[\(\{]\s*[0-9Il|]+\s*[\]\)\}]"#, options: .regularExpression) != nil
    }

    static func bodyTerms(_ input: String) -> [String] {
        input.split(separator: "|").map { ScreenReader.normalize(String($0)) }.filter { !$0.isEmpty }
    }

    static func bodyMatches(_ lines: [String], terms: [String]) -> Bool {
        guard !terms.isEmpty else { return false }
        let text = ScreenReader.normalize(lines.joined(separator: " "))
        return terms.contains { text.contains($0) }
    }

    struct ImageMatch {
        let index: Int
        let distance: Double
    }

    // A capture without OCR needs a closer match than an OCR-anchored capture.
    static let imageOnlyThreshold = 0.06

    static func image(_ look: Data, in recorded: [Data?], threshold: Double) -> ImageMatch? {
        var best: ImageMatch?
        var runnerUp = 1.0
        for (index, hash) in recorded.enumerated() {
            guard let hash else { continue }
            let distance = ImageFingerprint.distance(look, hash)
            if distance < (best?.distance ?? 1) {
                runnerUp = best?.distance ?? 1
                best = ImageMatch(index: index, distance: distance)
            } else {
                runnerUp = min(runnerUp, distance)
            }
        }
        guard let best, best.distance <= threshold,
              runnerUp - best.distance >= ImageFingerprint.requiredMargin else { return nil }
        return best
    }

    static func text(_ value: String, in recorded: [String]) -> Int? {
        let option = ScreenReader.normalize(value)
        guard !option.isEmpty else { return nil }
        let scores = recorded.enumerated().compactMap { index, line -> (Int, Double)? in
            let normalized = ScreenReader.normalize(line)
            guard !normalized.isEmpty else { return nil }
            if option == normalized { return (index, 1) }
            let similarity = ScreenReader.similarity(option, normalized)
            let contained = min(option.count, normalized.count) >= 8
                && (normalized.contains(option) || option.contains(normalized))
            return similarity >= 0.75 || contained ? (index, max(similarity, 0.75)) : nil
        }.sorted { $0.1 > $1.1 }
        guard let best = scores.first else { return nil }
        if scores.count > 1 {
            let next = scores[1].1
            guard best.1 == 1 ? next < 1 : best.1 - next >= 0.05 else { return nil }
        }
        return best.0
    }

    static func retryDelay(milliseconds: Int, retries: Int) -> Duration {
        .milliseconds(max(1, milliseconds)) * (1 + min(retries, 2))
    }
}
