import AppKit

let cliArgs = Set(CommandLine.arguments.dropFirst().map { $0.lowercased() })
if cliArgs.contains("--check") {
    exit(CampusPortalClient.testInternetOnline() ? 0 : 1)
}

let app = NSApplication.shared
let appDelegate = AppDelegate(startInTray: cliArgs.contains("--tray") || cliArgs.contains("--silent"))
app.delegate = appDelegate
app.run()
