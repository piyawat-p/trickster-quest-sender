import Foundation
import Network

struct BrowserDialog: Decodable {
    let session: UUID
    let active: Bool
    let focused: Bool
    let open: Bool
    let signature: String
    let option: String
    let lines: [String]
    let body: [String]?

    var bodyLines: [String] {
        // Older versions of the extension included these lines in the shared text list.
        body ?? lines.filter { !DialogPageMatching.isOptionLine($0) }
    }
}

/// Receives snapshots from the explicitly paired browser tab on loopback.
final class BrowserDialogReader: @unchecked Sendable {
    private static let origin = "chrome-extension://ghpamapeechooemmlpknknfcncikgbmh"
    private let queue = DispatchQueue(label: "TricksterQuestSender.BrowserDialog")
    private let listener: NWListener
    private var latest: (BrowserDialog, ContinuousClock.Instant)?

    init?() {
        let parameters = NWParameters.tcp
        parameters.requiredLocalEndpoint = .hostPort(host: "127.0.0.1", port: 47651)
        guard let listener = try? NWListener(using: parameters) else { return nil }
        self.listener = listener
        listener.newConnectionHandler = { [weak self] connection in
            guard let self else { connection.cancel(); return }
            connection.start(queue: self.queue)
            self.queue.asyncAfter(deadline: .now() + 2) { connection.cancel() }
            self.receive(connection)
        }
        listener.start(queue: queue)
    }

    deinit { listener.cancel() }

    func current() -> BrowserDialog? {
        queue.sync {
            guard let (snapshot, received) = latest,
                  received.duration(to: .now) < .milliseconds(1500) else { return nil }
            return snapshot
        }
    }

    private func receive(_ connection: NWConnection, pending: Data = Data()) {
        connection.receive(minimumIncompleteLength: 1, maximumLength: 16_384) { [weak self] data, _, complete, error in
            guard let self, error == nil else { connection.cancel(); return }
            let bytes = pending + (data ?? Data())
            guard bytes.count <= 20_480 else { connection.cancel(); return }
            if let status = self.process(bytes) {
                let response = "HTTP/1.1 \(status)\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
                connection.send(content: Data(response.utf8), completion: .contentProcessed { _ in connection.cancel() })
            } else if complete {
                connection.cancel()
            } else {
                self.receive(connection, pending: bytes)
            }
        }
    }

    private func process(_ bytes: Data) -> String? {
        guard let delimiter = bytes.range(of: Data("\r\n\r\n".utf8)) else { return nil }
        guard let header = String(data: bytes[..<delimiter.lowerBound], encoding: .utf8) else { return "400 Bad Request" }
        let lines = header.components(separatedBy: "\r\n")
        guard lines.first == "POST /dialog HTTP/1.1" else { return "404 Not Found" }
        var headers: [String: String] = [:]
        for line in lines.dropFirst() {
            let pair = line.split(separator: ":", maxSplits: 1)
            guard pair.count == 2 else { return "400 Bad Request" }
            let name = pair[0].lowercased()
            guard headers[name] == nil else { return "400 Bad Request" }
            headers[name] = pair[1].trimmingCharacters(in: .whitespaces)
        }
        guard headers["origin"] == Self.origin else { return "403 Forbidden" }
        guard headers["transfer-encoding"] == nil,
              let length = headers["content-length"].flatMap(Int.init),
              (1...16_384).contains(length) else { return "400 Bad Request" }
        let body = bytes[delimiter.upperBound...]
        guard body.count >= length else { return nil }
        guard let snapshot = try? JSONDecoder().decode(BrowserDialog.self, from: body.prefix(length)) else {
            return "400 Bad Request"
        }
        if snapshot.active && (snapshot.focused || latest == nil) || latest?.0.session == snapshot.session {
            latest = (snapshot, .now)
        }
        return "204 No Content"
    }
}
