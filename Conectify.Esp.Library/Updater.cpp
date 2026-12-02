#include <Arduino.h>
#include "Updater.h"

#if defined(ARDUINO_ARCH_ESP8266)
#include <ESP8266WiFi.h>
#include <ESP8266HTTPClient.h>
#include <ESP8266httpUpdate.h>
#include <WiFiClientSecure.h>
#elif defined(ESP32)
#include <WiFi.h>
#include <HTTPClient.h>
#include <Update.h>
#else
#error Architecture unrecognized by this code.
#endif

#include "DebugMessageLib.h"

const unsigned long UpdateCheckIntervalMs = 600000;

Updater::Updater()
{
    lastCheck = 0;
}

void Updater::TryUpdate(const char *token, bool force)
{
    TryUpdate(token, "https://updaterapi.premiumasp.net/", force);
}

// The MAC as 12 hex digits, last byte first (identifies the device on the update server)
static void DeviceMacHex(char *buffer, size_t size)
{
#if defined(ESP32)
    snprintf(buffer, size, "%012llx", ESP.getEfuseMac());
#else
    uint8_t mac[6];
    WiFi.macAddress(mac);
    snprintf(buffer, size, "%02x%02x%02x%02x%02x%02x", mac[5], mac[4], mac[3], mac[2], mac[1], mac[0]);
#endif
}

void Updater::TryUpdate(const char *token, const char *baseUrl, bool force)
{
    if (!force && millis() - lastCheck < UpdateCheckIntervalMs)
    {
        return;
    }
    lastCheck = millis();

    // --- Normalize base URL ---
    char normalizedBase[128];
    size_t len = strlen(baseUrl);
    snprintf(normalizedBase, sizeof(normalizedBase), (len > 0 && baseUrl[len - 1] == '/') ? "%s" : "%s/", baseUrl);

    char mac[13];
    DeviceMacHex(mac, sizeof(mac));

    // --- Construct URLs ---
    char url[256];
    snprintf(url, sizeof(url), "%sdevice/download/%s/%s", normalizedBase, token, mac);
    char doneUrl[256];
    snprintf(doneUrl, sizeof(doneUrl), "%sdevice/update-done/%s/%s", normalizedBase, token, mac);
    DebugMessage(url);

    // SECURITY: the server certificate is not verified and the firmware is not signed
#if defined(ARDUINO_ARCH_ESP8266)
    WiFiClientSecure client;
    client.setInsecure();
    ESPhttpUpdate.rebootOnUpdate(false);
    t_httpUpdate_return result = ESPhttpUpdate.update(client, url);
    if (result != HTTP_UPDATE_OK)
    {
        DebugMessage("UPDATE: no update (" + String((int)result) + ") " + ESPhttpUpdate.getLastErrorString());
        return;
    }

    DebugMessage("UPDATE: Update ended");
    HTTPClient http;
    http.begin(client, doneUrl);
    http.GET();
    http.end();
    DebugMessage("Rebooting");
    ESP.restart();
#else
    HTTPClient http;
    http.begin(url);

    int httpCode = http.GET();
    if (httpCode == HTTP_CODE_OK)
    {
        DebugMessage("Got update. Loading");
        int contentLength = http.getSize();
        if (contentLength > 0)
        {
            bool canBegin = Update.begin(contentLength);
            if (canBegin)
            {
                DebugMessage("UPDATE: Writing update");

                WiFiClient *client = http.getStreamPtr();
                size_t written = Update.writeStream(*client);
                if (written == (size_t)contentLength)
                {
                    DebugMessage("UPDATE: New firmware length is correct");
                    if (Update.end())
                    {
                        DebugMessage("UPDATE: Update ended");
                        if (Update.isFinished())
                        {
                            DebugMessage(doneUrl);
                            http.end();
                            http.begin(doneUrl);
                            http.GET();
                            http.end();
                            DebugMessage("Rebooting");
                            ESP.restart();
                        } else{ DebugMessage("UPDATE: Update ended, but it is not finished");}
                    } else{ DebugMessage("UPDATE: Update did not end");}
                } else{ DebugMessage("UPDATE: Written length != length of firmware");}
            } else {
                DebugMessage("UPDATE: Can begin is false");
            }
        }
    }

    http.end();
#endif
}
