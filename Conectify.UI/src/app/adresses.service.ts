import { Injectable } from '@angular/core';
import { environment } from 'src/environments/environment';

@Injectable({
  providedIn: 'root'
})
export class AdressesService {

  private serverURL: string = AdressesService.replaceServerHost(environment.serverUrl + "/api/")
  private automatizationURL: string = AdressesService.replaceServerHost(environment.automatizationURL + "/api/")
  private historyURL: string = AdressesService.replaceServerHost(environment.historyUrl + "/api/")
  private dashboardURL: string = AdressesService.replaceServerHost(environment.dashboardUrl + "/api/")
  private uiServiceURL: string = AdressesService.replaceServerHost(environment.uiServiceUrl + "/api/")

  constructor() { }

  getUiSensors(): string {
    return this.uiServiceURL + "ui/sensors"
  }

  getUiActuators(): string {
    return this.uiServiceURL + "ui/actuators"
  }

  getUiSensorValues(id: string): string {
    return this.uiServiceURL + "ui/sensor/" + id + "/values"
  }

  getActiveSensorIds(): string {
    return this.historyURL + "device/sensors"
  }

  getSensorDetail(id: string): string {
    return this.serverURL + "sensors/" + id;
  }

  postSensor():string{
    return this.serverURL + "sensors";
  }

  postSensorMetadata():string{
    return this.serverURL + "sensors/metadata";
  }

    postDeviceMetadata():string{
    return this.serverURL + "device/metadata";
  }

  postActuatorMetadata():string{
    return this.serverURL + "actuators/metadata";
  }

  getDeviceDetail(id: string): string {
    return this.serverURL + "device/" + id;
  }

  getAllDevices(): string {
    return this.serverURL + "device/all";
  }

  postDevice():string{
    return this.serverURL + "device";
  }

  getActiveActuatorsIds(): string {
    return this.historyURL + "device/actuators"
  }

  getAllActuatorsForDevice(id: string) : string{
    return this.serverURL + "actuators/by-device/" + id;
  }

  getAllSensorsForDevice(id: string) : string{
    return this.serverURL + "sensors/by-device/" + id;
  }

  getAllActuatorsDetails(): string{
    return this.serverURL+ "actuators/all";
  }

  getActuatorDetail(id: string): string{
    return this.serverURL+ "actuators/" + id;
  }

  getActuatorMetdatas(id: string):string{
    return this.serverURL + "actuators/" + id + "/metadata";
  }

  getSensorMetdatas(id: string):string{
    return this.serverURL + "sensors/" + id + "/metadata";
  }

  getDeviceMetdatas(id: string):string{
    return this.serverURL + "device/" + id + "/metadata";
  }

  getAllSensorsDetails(): string{
    return this.serverURL + "sensors/all"
  }

  getSensorValues(id: string): string{
    return this.historyURL + "data/" + id + "/values";
  }

  getLatestSensorValue(id: string): string{
    return this.serverURL + "sensors/lastValue/" + id;
  }

  getAllMetadata(){
    return this.serverURL + "metadata/all"
  }

  subscribeToAll(id:string){
    return this.serverURL + "subscribe/"+id+"/all"
  }

  postMetadata(){
    return this.serverURL + "metadata"
  }

  createRule(behaviourId: string, functionId?: string) : string{
    const rule = this.automatizationURL + "rule/create/" + behaviourId;

    return functionId ? rule + "?functionId=" + functionId : rule;
  }

  allFunctions(): string {
    return this.automatizationURL + "function/all";
  }

  function(): string {
    return this.automatizationURL + "function";
  }

  functionById(functionId: string): string {
    return this.automatizationURL + "function/" + functionId;
  }

  functionPort(functionId: string): string {
    return this.automatizationURL + "function/" + functionId + "/port";
  }

  moveRuleToFunction(ruleId: string): string {
    return this.automatizationURL + "function/rule/" + ruleId;
  }

  moveFunctionToParent(functionId: string): string {
    return this.automatizationURL + "function/" + functionId + "/parent";
  }
  
  allRules() : string{
    return this.automatizationURL + "rule/all"
  }

  editRule(id: string){
    return this.automatizationURL + "rule/" + id;
  }

  behaviourList() : string{
    return this.automatizationURL + "behaviour/all"
  }

  behaviour(behaviourId: string) : string{
    return this.automatizationURL + "behaviour/" + behaviourId
  }

  connectionChange(source: string, destination: string){
    return this.automatizationURL + "rule/connection/"+source+"/"+destination;
  }

  parameterChange(source: string, destination: string){
    return this.automatizationURL + "rule/parameter/"+source+"/"+destination;
  }
  
  allConnections(){
    return this.automatizationURL + "rule/connections"
  }

  customInput(){
    return this.automatizationURL + "rule/input"
  }

  getUserId(username: string){
    return this.serverURL + "user/"+username;
  }
  getDashboards(userId: string){
    return this.dashboardURL + "dashboard/all/" + userId;
  }

  getDashboard(dashboardId: string){
    return this.dashboardURL + "dashboard/" + dashboardId;
  }

  addDashboard(){
    return this.dashboardURL + "dashboard";
  }

  addDashboardDevice(idDashboard: string){
    return this.dashboardURL + "dashboard/"+ idDashboard + "/device";
  }

  dashboardMap(dashboardId: string){
    return this.dashboardURL + "dashboard/" + dashboardId + "/map";
  }

  removeDashboardDevice(dashboardId: string, deviceId: string){
    return this.dashboardURL + "dashboard/"+ dashboardId + "/device/" + deviceId;
  }

  deleteMetadata(id: string){
    return this.serverURL + "metadata/" + id;
  }

  addInputNode() {
    return this.automatizationURL + "rule/addinputnode";
  }

  addOutputNode() {
    return this.automatizationURL + "rule/addoutputnode";
  }

  rule(ruleId: string){
    return this.automatizationURL + "rule/" + ruleId;
  }

  testRule(ruleId: string){
    return this.automatizationURL + "rule/" + ruleId + "/test";
  }

  outputValues(){
    return this.automatizationURL + "rule/values";
  }

  /** Host the app reaches the server on: the page's host, or the one from environment when the page runs on localhost. */
  static serverHost(): string {
    return new URL(AdressesService.replaceServerHost(environment.serverUrl)).hostname;
  }

  /**
   * A link stored in metadata (e.g. "Source") with every "<server>" replaced by serverHost(),
   * so "<server>:5010/api" opened from server.home becomes "http://server.home:5010/api".
   * A link without a scheme gets "http://".
   */
  static resolveServerLink(link: string): string {
    const resolved = link.trim().replace(/<server>/gi, AdressesService.serverHost());
    return /^[a-z][a-z\d+.-]*:\/\//i.test(resolved) ? resolved : "http://" + resolved;
  }

  static replaceServerHost(url: string): string {
  try {
    const currentHost = window.location.hostname;
    if (!currentHost || currentHost === 'localhost') {
      return url;
    }

    const parsedUrl = new URL(url);
    if (parsedUrl.hostname === environment.serverHome || parsedUrl.hostname === 'localhost') {
      parsedUrl.hostname = currentHost;
      return parsedUrl.toString();
    }

    return url;
  } catch {
    return url;
  }
}

}
