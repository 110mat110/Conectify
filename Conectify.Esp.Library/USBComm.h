#ifndef USBComm_h
#define USBComm_h

#include <Arduino.h>

// Configuration over the serial line: <command character><value>#
class  USBComm
{
private:
    String USBMessage = "";
    bool waitForFirstByte = true;
    char USBDecodeChar = 'a';
    void ProcessMessage();

    const char SetSSID = '0';
    const char SetPassword = '1';
    const char SetId = '2';
    const char SetServer = '3';
    const char SetWiFiTimer = '4';
    const char SetSensoricTimer = '5';
    const char SetDebuggingMessages = '6';
    const char ClearEEPROMcmd = '7';
    const char ForceTriggerSensor ='8';

    const char ReconnectWifi = 'w';
    const char WriteToEEPRom = 'q';

public:
    bool receivedMessage = false; //USB received message
    void ProcessIncomingChar(char c);
    void Reset();
    bool ReadMessage();
};


#endif
