
#include "USBComm.h"
#include "DebugMessageLib.h"
#include "CommandHandler.h"
#include "ConstantsDeclarations.h"
#include "GlobalVariables.h"

void USBComm::ProcessIncomingChar(char inChar){
  if(inChar == USBCommEndChar){
      ProcessMessage();
      GetGlobalVariables()->SetLedOFF();
  }else{
    if(waitForFirstByte){
        GetGlobalVariables()->SetLedON();
        USBDecodeChar = inChar;
        waitForFirstByte = false;
    } else {
      USBMessage += inChar;
    }
  }
}

void USBComm::Reset(){
    waitForFirstByte = true;
    receivedMessage = true;
    USBMessage = "";
}

bool USBComm::ReadMessage(){
    bool retValue = receivedMessage;
    receivedMessage = false;
    return retValue;
}

void USBComm::ProcessMessage(){
  DebugMessage("ProcessMessage");
  if(USBDecodeChar == SetSSID) HandleCommand("",CommandWifiName, 0,USBMessage);
  else if(USBDecodeChar == SetPassword) HandleCommand("",CommandWifiPassword, 0, USBMessage);
  else if(USBDecodeChar == SetId) HandleCommand("",CommandSetId, 0, USBMessage);
  else if(USBDecodeChar == SetServer) HandleCommand("",CommandSetAddress, 0, USBMessage);
  else if(USBDecodeChar == SetWiFiTimer) HandleCommand("",CommandWifiRefreshTimer, USBMessage.toInt(), "");
  else if(USBDecodeChar == SetSensoricTimer) HandleCommand("",CommandSensorTimer, USBMessage.toInt(),"");
  else if(USBDecodeChar == SetDebuggingMessages) HandleCommand("",CommandDebugMessage, USBMessage.toInt(), "");
  else if(USBDecodeChar == ClearEEPROMcmd) HandleCommand("",CommandClearEEPRom, 0,"");
  else if(USBDecodeChar == ForceTriggerSensor) HandleCommand("",CommandTriggerSensor,  0, "");
  else if(USBDecodeChar == ReconnectWifi) HandleCommand("",CommandReconnectWifi, 0, "");
  else if(USBDecodeChar == WriteToEEPRom) HandleCommand("",CommandSaveToEEPRom, 0, "");

  Reset();
}
