#ifndef KLIPPYFACE_CONFIG_FETCHER_H
#define KLIPPYFACE_CONFIG_FETCHER_H

#include <Arduino.h>

class ConfigFetcher {
public:
    // The config as text the caller owns (delete[]), or nullptr when it couldn't be had;
    // ConfigHealth then says why
    char* fetchConfig(const String& host, uint16_t port, bool useTls, bool tlsVerify, const String& mac);

private:
    static const int HTTP_TIMEOUT_MS = 5000;
};

#endif
