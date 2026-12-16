#include "display/StatusScreen.h"

#include <string>

#include "config/Settings.h"
#include "display/FontText.h"
#include "display/Renderer.h"
#include "KlippyfaceVersion.h"

static const uint32_t COLOR_TITLE = 0x33CCFF;
static const uint32_t COLOR_PROBLEM = 0xFFB020;
static const uint32_t COLOR_TEXT = 0xFFFFFF;
static const uint32_t COLOR_FAINT = 0x808080;
static const uint32_t COLOR_DOT_OFF = 0x404040;

static const uint8_t DOT_COUNT = 3;

struct StatusText {
    const char* title = "";
    String      lines[3];
    bool        problem = false;
};

static StatusText statusText(const NodeStatus::Snapshot& status) {
    StatusText text;
    switch (status.stage) {
        case NodeStatus::Starting:
            text.title = "Starting";
            break;
        case NodeStatus::Setup:
            text.title = "Setup";
            text.lines[0] = "Join WiFi";
            text.lines[1] = "Klippyface-Setup";
            text.lines[2] = status.detail1[0] ? status.detail1 : "then 192.168.4.1";
            break;
        case NodeStatus::WifiConnecting:
            text.title = "WiFi";
            text.problem = status.detail2[0] != '\0';
            // With the signal to show as well, "Connecting to" makes room for it
            if (status.detail3[0]) {
                text.lines[0] = status.detail1;
                text.lines[1] = status.detail2;
                text.lines[2] = status.detail3;
            } else {
                text.lines[0] = "Connecting to";
                text.lines[1] = status.detail1;
                text.lines[2] = status.detail2;
            }
            break;
        case NodeStatus::FindingServer:
            text.title = "Server";
            text.lines[0] = "Looking for the";
            text.lines[1] = "Klippyface server";
            text.lines[2] = status.detail1;
            break;
        case NodeStatus::ServerConnecting:
            text.title = "Server";
            text.lines[0] = "Connecting to";
            text.lines[1] = status.detail1;
            text.lines[2] = status.detail2;
            break;
        case NodeStatus::ServerOffline:
            text.title = "No server";
            text.lines[0] = "No answer from";
            text.lines[1] = status.detail1;
            text.lines[2] = status.detail2;
            text.problem = true;
            break;
        case NodeStatus::ServerStopped:
            text.title = "Server stopped";
            text.lines[0] = "Waiting for it";
            text.lines[1] = "to come back";
            break;
        case NodeStatus::Pending:
            text.title = "Almost there";
            text.lines[0] = "Accept me on the";
            text.lines[1] = "Nodes page";
            text.lines[2] = status.detail1;
            break;
        case NodeStatus::LoadingConfig:
            text.title = "Connected";
            text.lines[0] = "Loading faces";
            text.lines[2] = status.detail1;
            break;
        case NodeStatus::NoDisplays:
            text.title = "No display";
            text.lines[0] = "Add one on the";
            text.lines[1] = "Nodes page";
            text.problem = true;
            break;
        case NodeStatus::Online:
            text.title = "Online";
            break;
    }
    return text;
}

bool statusAnimates(NodeStatus::Stage stage) {
    return stage != NodeStatus::ServerStopped && stage != NodeStatus::NoDisplays
        && stage != NodeStatus::Online;
}

// Firmware version and the end of the MAC address, to tell boards apart
static String footerText() {
    String mac = Settings::getNodeMac();
    mac.replace(":", "");
    String version = KLIPPYFACE_VERSION;
    // Test builds carry "+g<commit>": the version alone is enough here
    int plus = version.indexOf('+');
    if (plus > 0) version = version.substring(0, plus) + "+";
    return "v" + version + " " + mac.substring(mac.length() > 6 ? mac.length() - 6 : 0);
}

// One centred line in rows [top, top + rowH). Text too wide for the line (on a
// round panel, for the circle at those rows) drops to a smaller size, then is cut.
static void drawLine(DisplayDriver& display, const char* utf8, int16_t top, int16_t rowH,
                     uint8_t size, uint32_t color) {
    if (!display.rowsVisible(top, rowH)) return;

    std::string glyphs = toFontText(utf8);
    if (glyphs.empty()) return;

    int16_t avail = visibleWidth(display, top, rowH);
    while (size > 1 && (int16_t)(glyphs.length() * 6 * size) > avail) size--;
    size_t fits = avail > 0 ? avail / (6 * size) : 0;
    if (glyphs.length() > fits) glyphs.resize(fits);
    if (glyphs.empty()) return;

    int16_t textW = (int16_t)(glyphs.length() * 6 * size);
    display.setTextColor(color);
    display.setTextSize(size);
    display.setCursor((display.width() - textW) / 2, top + (rowH - 8 * size) / 2);
    display.print(glyphs.c_str());
}

void renderStatus(DisplayDriver& display, const NodeStatus::Snapshot& status, uint32_t dotStep) {
    StatusText text = statusText(status);

    // Panels from 200 px up get double-size text and a "klippyface" header
    bool big = display.width() >= 200 && display.height() >= 200;
    uint8_t size = big ? 2 : 1;
    int16_t gap = big ? 6 : 1;
    int16_t rowH = 8 * size + gap;
    int16_t smallH = 8 + gap;
    int16_t dot = big ? 6 : 2;
    int16_t dotsH = dot + 2 * gap;
    bool header = display.height() >= 100;

    int16_t total = (header ? smallH + gap : 0) + rowH + gap + 3 * rowH + dotsH + smallH;
    int16_t y = (display.height() - total) / 2;

    display.clear(0);

    if (header) {
        drawLine(display, "klippyface", y, smallH, 1, COLOR_FAINT);
        y += smallH + gap;
    }

    drawLine(display, text.title, y, rowH, size, text.problem ? COLOR_PROBLEM : COLOR_TITLE);
    y += rowH + gap;

    for (const String& line : text.lines) {
        drawLine(display, line.c_str(), y, rowH, size, COLOR_TEXT);
        y += rowH;
    }

    if (statusAnimates(status.stage) && display.rowsVisible(y, dotsH)) {
        int16_t pitch = dot * 3;
        int16_t x = (display.width() - (DOT_COUNT - 1) * pitch - dot) / 2;
        for (uint8_t i = 0; i < DOT_COUNT; i++) {
            bool lit = i == dotStep % DOT_COUNT;
            // One-bit panels can't dim a dot, so only the lit one is drawn
            if (lit || display.isColor())
                display.fillRect(x + i * pitch, y + gap, dot, dot, lit ? COLOR_TEXT : COLOR_DOT_OFF);
        }
    }
    y += dotsH;

    drawLine(display, footerText().c_str(), y, smallH, 1, COLOR_FAINT);
}
