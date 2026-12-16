#include "display/NodeStatus.h"

#include <freertos/FreeRTOS.h>

static const char* TAG = "STATUS";

static portMUX_TYPE s_lock = portMUX_INITIALIZER_UNLOCKED;
static NodeStatus::Snapshot s_status;

static const char* stageName(NodeStatus::Stage stage) {
    switch (stage) {
        case NodeStatus::Starting:         return "starting";
        case NodeStatus::Setup:            return "setup";
        case NodeStatus::WifiConnecting:   return "connecting to WiFi";
        case NodeStatus::FindingServer:    return "looking for the server";
        case NodeStatus::ServerConnecting: return "connecting to the server";
        case NodeStatus::ServerOffline:    return "server not answering";
        case NodeStatus::ServerStopped:    return "server stopped";
        case NodeStatus::Pending:          return "waiting to be accepted";
        case NodeStatus::LoadingConfig:    return "waiting for config";
        case NodeStatus::NoDisplays:       return "no display configured";
        case NodeStatus::Online:           return "online";
    }
    return "?";
}

void NodeStatus::set(Stage stage, const char* detail1, const char* detail2,
                     const char* detail3) {
    bool stageChanged = false;

    portENTER_CRITICAL(&s_lock);
    if (stage != s_status.stage
            || strncmp(detail1, s_status.detail1, DETAIL_LEN - 1) != 0
            || strncmp(detail2, s_status.detail2, DETAIL_LEN - 1) != 0
            || strncmp(detail3, s_status.detail3, DETAIL_LEN - 1) != 0) {
        stageChanged = stage != s_status.stage;
        s_status.stage = stage;
        strlcpy(s_status.detail1, detail1, DETAIL_LEN);
        strlcpy(s_status.detail2, detail2, DETAIL_LEN);
        strlcpy(s_status.detail3, detail3, DETAIL_LEN);
        s_status.version++;
    }
    portEXIT_CRITICAL(&s_lock);

    if (stageChanged) Serial.printf("[%s] %s\n", TAG, stageName(stage));
}

NodeStatus::Snapshot NodeStatus::get() {
    portENTER_CRITICAL(&s_lock);
    Snapshot copy = s_status;
    portEXIT_CRITICAL(&s_lock);
    return copy;
}
