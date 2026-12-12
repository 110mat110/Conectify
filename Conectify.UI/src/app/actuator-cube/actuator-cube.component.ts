import { Overlay } from '@angular/cdk/overlay';
import { Component, ElementRef, EventEmitter, Input, NgZone, OnDestroy, OnInit, Output, Renderer2, ViewContainerRef, ChangeDetectionStrategy } from '@angular/core';
import { Actuator } from 'src/models/actuator';
import { IOType } from 'src/models/IOType';
import { Metadata } from 'src/models/metadata';
import { Device } from 'src/models/thing';
import { UiActuator } from 'src/models/UiActuator';
import { UiIcon, UiValue } from 'src/models/UiCube';
import { BEFetcherService } from '../befetcher.service';
import { MessagesService } from '../messages.service';
import { OutputCreatorService } from '../output-creator.service';
import { WebsocketService } from '../websocket.service';
import { DashboardParams } from 'src/models/Dashboard/DashboardParams';
import { Router } from '@angular/router';
import { Subscription } from 'rxjs';
import { PinMenu } from '../map-pin/pin-menu';
import { MetadataIconService } from '../metadata-icon.service';


@Component({
    selector: 'app-actuator-cube',
    templateUrl: './actuator-cube.component.html',
    styleUrls: ['./actuator-cube.component.css'],
    changeDetection: ChangeDetectionStrategy.Eager,
    standalone: false
})
export class ActuatorCubeComponent implements OnInit, OnDestroy {

  @Input() actuatorId?: {id: string, visible: boolean, preloaded?: UiActuator};
  @Input() params?: DashboardParams;
  // Compact form for the map dashboard: a toggle chip, the rest in a radial menu.
  @Input() compact = false;
  // The radial menu of the compact form opened / closed - a map cluster moves the pin to its centre meanwhile.
  @Output() menuOpenChange = new EventEmitter<boolean>();
  public actuator?: Actuator;
  public device?: Device;
  public latestVal?: UiValue;
  public showName?: string = undefined;
  public icons: UiIcon[] = [];
  iotype: number = IOType.Undefined;
  stringvalue: string = "";
  numericvalue: number | undefined = undefined;
  metadatas: Metadata[] = [];
  maxValue: number = 0;
  minValue: number = 0;
  metadataValue: number = 0;

  // Cover: this actuator drives "up", coverDownActuatorId drives "down" (CoverDown metadata).
  private static readonly CoverDownMetadataId = "0549250b-9e19-4c31-8d0f-ef6143eafdaa";
  coverDownActuatorId?: string;
  coverDownSensorId?: string;
  coverDownVal?: UiValue;
  // Cover slats, 0 closed - 100 open (CoverTilt metadata).
  coverTiltActuatorId?: string;
  coverTiltSensorId?: string;
  coverTiltVal?: UiValue;
  // Cover position as the device counts it, 0 closed - 100 open (CoverPosition metadata, a sensor).
  coverPositionSensorId?: string;
  coverPositionVal?: UiValue;

  readonly IOType = IOType;
  readonly menu: PinMenu;
  readonly ringAngle = PinMenu.angle;
  readonly levels = [0.25, 0.5, 0.75];
  readonly presetColors = ['#ffffff', '#ff3b30', '#ffbe0b', '#38b000', '#3a86ff', '#9b5de5'];
  triggerFlash = false;
  private wsSubscription?: Subscription;

  constructor(public messenger: MessagesService, private websocketService: WebsocketService, private be: BEFetcherService, public overlay: Overlay, public viewContainerRef: ViewContainerRef, private output: OutputCreatorService, private router: Router,
    private iconService: MetadataIconService, host: ElementRef<HTMLElement>, renderer: Renderer2, zone: NgZone) {
    this.menu = new PinMenu(host, renderer, zone, open => this.menuOpenChange.emit(open));
  }

  ngOnInit(): void {
    this.refreshActualStatus();
  }

  ngOnDestroy(): void {
    this.wsSubscription?.unsubscribe();
    this.menu.destroy();
  }

  // Subscribes once - refreshActualStatus() runs again on every cube click.
  private listenToWebsocket(): void {
    if (this.wsSubscription) return;
    this.wsSubscription = this.websocketService.receivedMessages.subscribe(msg => {
      this.HandleIncomingValue(msg);
    });
  }

  HandleIncomingValue(msg: any) : void{
    var id = msg.sourceId;
    if(id && this.actuator?.sensorId && id == this.actuator?.sensorId){
      this.setLatestVal(msg);
    }
    if (id && this.coverDownSensorId && id == this.coverDownSensorId) {
      this.coverDownVal = msg;
    }
    if (id && this.coverTiltSensorId && id == this.coverTiltSensorId) {
      this.coverTiltVal = msg;
    }
    if (id && this.coverPositionSensorId && id == this.coverPositionSensorId) {
      this.coverPositionVal = msg;
    }
  }

  setLatestVal(val: UiValue | undefined) {
    this.latestVal = val ?? undefined;
  }

  refreshActualStatus() {
    if (!this.actuatorId) return;
    const id = this.actuatorId.id;

    if (this.actuatorId.preloaded) {
      this.initFromPreloaded(this.actuatorId.preloaded);
      return;
    }

    this.initFromHttp(id);
  }

  private initFromPreloaded(preloaded: UiActuator): void {
    // The UI service already parsed the IOType metadata and resolved name/visibility/icons.
    this.actuator = {
      id: preloaded.id,
      name: preloaded.name,
      sourceDeviceId: preloaded.deviceId,
      sensorId: preloaded.sensorId,
      metadata: [],
    } as Actuator;

    this.device = { id: preloaded.deviceId, name: preloaded.deviceName } as Device;
    this.icons = preloaded.icons ?? [];
    this.iotype = preloaded.ioType;
    this.minValue = preloaded.minValue;
    this.maxValue = preloaded.maxValue;
    this.metadataValue = preloaded.metadataValue;
    this.showName = preloaded.showName ?? undefined;
    this.coverDownActuatorId = preloaded.coverDownActuatorId ?? undefined;
    this.coverDownSensorId = preloaded.coverDownSensorId ?? undefined;
    this.coverTiltActuatorId = preloaded.coverTiltActuatorId ?? undefined;
    this.coverTiltSensorId = preloaded.coverTiltSensorId ?? undefined;
    this.coverPositionSensorId = preloaded.coverPositionSensorId ?? undefined;
    if (this.actuatorId) {
      this.actuatorId.visible = preloaded.visible;
    }

    // The preloaded values are only the starting point: a click on the cube runs this again and must not
    // replace what the websocket has reported since with the older values from page load.
    this.coverDownVal ??= preloaded.coverDownLatest ?? undefined;
    this.coverTiltVal ??= preloaded.coverTiltLatest ?? undefined;
    this.coverPositionVal ??= preloaded.coverPositionLatest ?? undefined;
    if (!this.latestVal && preloaded.latest) {
      this.setLatestVal(preloaded.latest);
    }

    this.listenToWebsocket();
  }

  private initFromHttp(id: string): void {
    this.be.getActuatorMetadatas(id).subscribe(x => {
      this.metadatas = x;
      this.icons = x.map(m => ({ name: m.name, stringValue: m.stringValue }));
      this.processMetadata();
    });

    this.be.getActuatorDetail(id).subscribe(x => {
      this.actuator = x;
      this.listenToWebsocket();
      if (!this.latestVal) {
        this.be.getLatestSensorValue(this.actuator.sensorId).subscribe(x => this.setLatestVal(x));
      }
      if (this.actuator.sourceDeviceId) {
        this.be.getDevice(this.actuator.sourceDeviceId).subscribe(x => this.device = x);
      }
    });

    if (this.latestVal) {
      this.stringvalue = this.latestVal.stringValue;
      this.numericvalue = this.latestVal.numericValue ?? undefined;
    }
  }

  cubeClick() {
    this.refreshActualStatus();
  }

  onButtonClick() {
    this.sendn(this.latestVal?.stringValue ?? this.stringvalue, this.maxValue);
  }

  offbuttonClick() {
    this.sendn(this.latestVal?.stringValue ?? this.stringvalue, this.minValue);
  }

  onSliderChange(value: string) {
    this.numericvalue = Number(value);
    this.sendn(this.stringvalue, Number(value));
  }

  onCCT(value: string){
    this.sendn(value, this.latestVal?.numericValue?? 0);
  }

  triggerButtonClick(){
    this.sendn("", this.metadataValue);
  }

  onColorChange(stringvalue: string){
    this.stringvalue = stringvalue;
    this.sendn(this.stringvalue, this.maxValue);
  }

  sendn(stringValue: string, numericValue: number): void {
    if (this.actuator) {
      this.sendTo(this.actuator.id, stringValue, numericValue);
    }
  }

  private sendTo(actuatorId: string, stringValue: string, numericValue: number): void {
    let action = this.output.createBaseAction(actuatorId, numericValue, stringValue, "");
    this.websocketService.SendMessage(action);
  }

  // Cover: a direction holds until STOP or the opposite direction is pressed - that one zeroes the old
  // direction first, so two relays never run against each other.
  private get coverRunValue(): number {
    return this.maxValue > this.minValue ? this.maxValue : 100;
  }

  get coverDirection(): 'up' | 'down' | 'stopped' {
    if ((this.latestVal?.numericValue ?? this.minValue) > this.minValue) return 'up';
    if ((this.coverDownVal?.numericValue ?? this.minValue) > this.minValue) return 'down';
    return 'stopped';
  }

  coverUp() {
    if (!this.actuator) return;
    if (this.coverDownActuatorId) this.sendTo(this.coverDownActuatorId, "", this.minValue);
    this.sendTo(this.actuator.id, "", this.coverRunValue);
  }

  coverDown() {
    if (!this.actuator || !this.coverDownActuatorId) return;
    this.sendTo(this.actuator.id, "", this.minValue);
    this.sendTo(this.coverDownActuatorId, "", this.coverRunValue);
  }

  coverStop() {
    if (!this.actuator) return;
    this.sendTo(this.actuator.id, "", this.minValue);
    if (this.coverDownActuatorId) this.sendTo(this.coverDownActuatorId, "", this.minValue);
  }

  /** Slats appear once the device has reported their position - a cover without slat control never does. */
  get hasTilt(): boolean {
    return !!this.coverTiltActuatorId && this.coverTiltVal?.numericValue != null;
  }

  get tiltValue(): number {
    return Math.round(this.coverTiltVal?.numericValue ?? 0);
  }

  setTilt(value: string) {
    if (this.coverTiltActuatorId) this.sendTo(this.coverTiltActuatorId, "", Number(value));
  }

  /** How far the cover is down, 0 (open) - 100 % (closed) - the device counts the other way. Calibrated covers only. */
  get coverClosed(): number | null {
    const position = this.coverPositionVal?.numericValue;
    return position == null ? null : Math.round(100 - position);
  }

  send(stringvalue: string, numericValue: string): void {
    var number = Number(numericValue);
    this.sendn(stringvalue, number);
  }

  SourceClick(){
    this.router.navigate(['/device/'+ this.actuator?.sourceDeviceId])
  }

  processMetadata() {
    var typeMetadata = this.metadatas.find(x => x.name === "IOType");
    if (typeMetadata) {
      this.iotype = IOType[typeMetadata.stringValue as keyof typeof IOType];
      this.minValue = typeMetadata.minVal;
      this.maxValue = typeMetadata.maxVal;
      this.metadataValue = typeMetadata.numericValue;
    }
    var visibilityMetadata = this.metadatas.find(x => x.name === "Visible");
    if(visibilityMetadata && this.actuatorId){
      this.actuatorId.visible = visibilityMetadata.numericValue > 0;
    }

    var nameMetadata = this.metadatas.find(x => x.name === "Name");
    if (nameMetadata) {
      this.showName = nameMetadata.stringValue;
    }

    var coverDownMetadata = this.metadatas.find(x => x.metadataId === ActuatorCubeComponent.CoverDownMetadataId || x.name === "CoverDown");
    if (this.iotype === IOType.Cover && coverDownMetadata?.stringValue) {
      this.coverDownActuatorId = coverDownMetadata.stringValue;
      this.be.getActuatorDetail(coverDownMetadata.stringValue).subscribe(down => {
        this.coverDownSensorId = down.sensorId;
        this.be.getLatestSensorValue(down.sensorId).subscribe(v => this.coverDownVal = v);
      });
    }

    var coverTiltMetadata = this.metadatas.find(x => x.name === "CoverTilt");
    if (this.iotype === IOType.Cover && coverTiltMetadata?.stringValue) {
      this.coverTiltActuatorId = coverTiltMetadata.stringValue;
      this.be.getActuatorDetail(coverTiltMetadata.stringValue).subscribe(tilt => {
        this.coverTiltSensorId = tilt.sensorId;
        this.be.getLatestSensorValue(tilt.sensorId).subscribe(v => this.coverTiltVal = v);
      });
    }

    var coverPositionMetadata = this.metadatas.find(x => x.name === "CoverPosition");
    if (this.iotype === IOType.Cover && coverPositionMetadata?.stringValue) {
      this.coverPositionSensorId = coverPositionMetadata.stringValue;
      this.be.getLatestSensorValue(coverPositionMetadata.stringValue).subscribe(v => this.coverPositionVal = v);
    }
  }

  // ----- compact (map pin) -----

  get isOn(): boolean {
    return (this.latestVal?.numericValue ?? this.minValue) > this.minValue;
  }

  /** Types whose main click toggles ON/OFF; the lit border shows the state. */
  get isToggle(): boolean {
    return this.iotype === IOType.Binary || this.iotype === IOType.Linear || this.iotype === IOType.Color || this.iotype === IOType.CCT;
  }

  /** Toggle types with more than ON/OFF get a knob that opens the radial menu. */
  get hasKnob(): boolean {
    return this.iotype === IOType.Linear || this.iotype === IOType.Color || this.iotype === IOType.CCT;
  }

  get pinLit(): boolean {
    if (this.iotype === IOType.Trigger) return this.triggerFlash;
    if (this.iotype === IOType.Cover) return this.coverDirection !== 'stopped';
    if (this.isToggle) return this.isOn;
    return false;
  }

  get pinAccent(): string {
    if (this.iotype === IOType.Color && this.latestColor) return this.latestColor;
    if (this.iotype === IOType.Trigger) return 'var(--color-accent)';
    return 'var(--color-success)';
  }

  get latestColor(): string | undefined {
    const color = this.latestVal?.stringValue;
    return color && /^#[0-9a-f]{3,8}$/i.test(color) ? color : undefined;
  }

  /** Dimmers show their level in the chip. */
  get pinNumber(): string | null {
    if (this.iotype !== IOType.Linear && this.iotype !== IOType.CCT) return null;
    const value = this.latestVal?.numericValue;
    return value == null ? null : String(Math.round(value * 10) / 10);
  }

  get pinMaterialIcon(): string {
    switch (this.iotype) {
      case IOType.Binary: return 'power_settings_new';
      case IOType.Linear: return 'tungsten';
      case IOType.Trigger: return 'touch_app';
      case IOType.CCT: return 'wb_incandescent';
      case IOType.Cover:
        return this.coverDirection === 'up' ? 'arrow_upward' : this.coverDirection === 'down' ? 'arrow_downward' : 'blinds';
      default: return 'tune';
    }
  }

  // Resolved once per icon list - the icon service logs every lookup, so not on every change detection.
  private pinIconFor?: UiIcon[];
  private pinIconSrc?: string;
  get pinIcon(): string | undefined {
    if (this.pinIconFor !== this.icons) {
      this.pinIconFor = this.icons;
      this.pinIconSrc = this.icons
        .map(icon => this.iconService.GetIconAdressForMetadata(icon.name, icon.stringValue))
        .find(pic => !!pic);
    }
    return this.pinIconSrc;
  }

  get displayName(): string {
    if (this.showName) return this.showName;
    const name = this.actuator?.name ?? '';
    return this.device?.name ? `${name} @ ${this.device.name}` : name;
  }

  /** Radius of the ring, grown so that many items (colour presets) do not overlap. */
  ringRadius(items: number): string {
    return Math.max(52, Math.ceil((items * 38) / (2 * Math.PI))) + 'px';
  }

  onPinClick(): void {
    if (this.params?.editable || this.menu.consumeClick()) return;

    if (this.isToggle) {
      this.isOn ? this.offbuttonClick() : this.onButtonClick();
    } else if (this.iotype === IOType.Trigger) {
      this.triggerButtonClick();
      this.triggerFlash = true;
      setTimeout(() => this.triggerFlash = false, 400);
    } else {
      this.menu.toggle();
    }
  }

  onKnobClick(): void {
    if (this.params?.editable) return;
    this.menu.toggle();
  }

  levelValue(share: number): number {
    return Math.round(this.minValue + (this.maxValue - this.minValue) * share);
  }

  setLevel(value: number): void {
    this.sendn(this.latestVal?.stringValue ?? this.stringvalue, value);
  }

  pinSource(): void {
    this.menu.close();
    this.SourceClick();
  }
}
