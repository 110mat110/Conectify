import {
  AfterViewInit, ChangeDetectionStrategy, Component, ElementRef, Input, NgZone, OnDestroy, OnInit, QueryList, Renderer2,
  ViewChild, ViewChildren,
} from '@angular/core';
import { MatDialog } from '@angular/material/dialog';
import { BEFetcherService } from 'src/app/befetcher.service';
import { DashboardApi, DashboardType, MapScale } from 'src/models/Dashboard/DashboardApi';
import { DasboardAddDeviceDialogComponent } from '../dasboard-add-device-dialog/dasboard-add-device-dialog.component';
import { Sensor } from 'src/models/sensor';
import { CdkDragDrop, CdkDragEnd, moveItemInArray } from '@angular/cdk/drag-drop';
import { DashboardParams } from 'src/models/Dashboard/DashboardParams';
import { EditDashboardDeviceApi } from 'src/models/Dashboard/EditDashboardDeviceApi';
import { DashboardDeviceApi } from 'src/models/Dashboard/DashboardDevice';
import { Actuator } from 'src/models/actuator';
import { UiSensor } from 'src/models/UiSensor';
import { UiActuator } from 'src/models/UiActuator';
import { forkJoin, Subscription } from 'rxjs';
import { PinMenu } from '../../map-pin/pin-menu';
import { PinBox, overlappingGroups, ringLayout } from '../../map-pin/pin-clusters';

interface GridItem {
  dashboardDevice: DashboardDeviceApi;
  sourceType: 'sensor' | 'actuator';
  sensorCube: { id: string[]; visible: boolean; position: { x: number; y: number }; preloaded?: UiSensor[] } | null;
  actuatorCube: { id: string; visible: boolean; position: { x: number; y: number }; preloaded?: UiActuator } | null;
}

/** Map pins that cover one another, shown as one "…" pin; opened, they spread on a ring around it. */
interface MapCluster {
  /** Ids of the members - stays the same while the same pins overlap, so an open cluster survives a re-measure. */
  key: string;
  /** Centre, % of the map. */
  x: number;
  y: number;
  /** Ring radius for the CSS, e.g. "64px". */
  radius: string;
  /** Per member: where it sits on the ring, px from the centre. */
  offsets: Map<string, { dx: number; dy: number }>;
  size: number;
  label: string;
}

/**
 * free: on its own spot. hidden: behind its cluster's "…" pin. ring: its cluster is open. focused: its own menu is
 * open, it took the place of the ring in the middle.
 */
interface PinPlace {
  state: 'free' | 'hidden' | 'ring' | 'focused';
  left: string;
  top: string;
  cluster?: string;
}

@Component({
    selector: 'app-dashboardcontent',
    templateUrl: './dashboardcontent.component.html',
    styleUrls: ['./dashboardcontent.component.css'],
    changeDetection: ChangeDetectionStrategy.Eager,
    standalone: false
})
export class DashboardcontentComponent implements OnInit, AfterViewInit, OnDestroy {
  @Input() dashboard: DashboardApi = null!;
  sensors: {
    apiSensor: DashboardDeviceApi;
    cube: { id: string[]; visible: boolean; position: { x: number; y: number }; preloaded?: UiSensor[] };
  }[] = [];
  actuators: {
    apiActuator: DashboardDeviceApi;
    cube: { id: string; visible: boolean; position: { x: number; y: number }; preloaded?: UiActuator };
  }[] = [];
  gridItems: GridItem[] = [];
  params: DashboardParams = { editable: false };
  sensorCursor: string = 'pointer';

  // ----- overlapping map pins -----
  @ViewChild('mapCanvas') private mapCanvasRef?: ElementRef<HTMLElement>;
  @ViewChildren('pinInner') private pinInners!: QueryList<ElementRef<HTMLElement>>;
  clusters: MapCluster[] = [];
  openCluster?: string;
  focusedPin?: string;
  private clusterOfPin = new Map<string, MapCluster>();
  private readonly clusterMenu: PinMenu;
  private resizeObserver?: ResizeObserver;
  private reclusterFrame = 0;
  private pinsChanged?: Subscription;

  constructor(private befetcher: BEFetcherService, public dialog: MatDialog, private zone: NgZone,
    host: ElementRef<HTMLElement>, renderer: Renderer2) {
    // A click on the open cluster or on any of its pins (their own menus included) keeps it open.
    this.clusterMenu = new PinMenu(host, renderer, zone,
      open => {
        if (!open) {
          this.openCluster = undefined;
          this.focusedPin = undefined;
        }
      },
      target => this.isInOpenCluster(target));
  }

  get isGrid(): boolean {
    return this.dashboard?.type === DashboardType.Grid;
  }

  get isMap(): boolean {
    return this.dashboard?.type === DashboardType.Map;
  }

  get mapUrl(): string | null {
    return this.dashboard?.mapVersion ? this.befetcher.dashboardMapUrl(this.dashboard.id, this.dashboard.mapVersion) : null;
  }

  /** Map position (0..MapScale) as a CSS percentage, kept inside the map. */
  mapPercent(value: number): number {
    return Math.min(Math.max(value, 0), MapScale) / (MapScale / 100);
  }

  trackDevice(_: number, item: GridItem): string {
    return item.dashboardDevice.id;
  }

  ngOnInit(): void {
    // Pull the fully-prepared sensor/actuator data (metadata + latest + 24h values) in a single
    // call, then hand each cube its data so it never has to fetch anything itself.
    forkJoin({
      uiSensors: this.befetcher.getUiSensors(),
      uiActuators: this.befetcher.getUiActuators(),
    }).subscribe({
      next: ({ uiSensors, uiActuators }) => this.buildDashboard(uiSensors, uiActuators),
      error: () => this.buildDashboard([], []),
    });
  }

  ngAfterViewInit(): void {
    this.pinsChanged = this.pinInners.changes.subscribe(() => this.observePins());
    this.observePins();
  }

  ngOnDestroy(): void {
    this.pinsChanged?.unsubscribe();
    this.resizeObserver?.disconnect();
    cancelAnimationFrame(this.reclusterFrame);
    this.clusterMenu.destroy();
  }

  // ----- overlapping map pins -----

  /**
   * Whether pins overlap depends on how big the map is shown and how wide each chip is (a value can grow longer), so
   * the map and every pin are watched for size changes. A moved pin does not change size - a drop re-measures itself.
   */
  private observePins(): void {
    if (typeof ResizeObserver === 'undefined') return;
    this.resizeObserver ??= new ResizeObserver(() => this.scheduleRecluster());
    this.resizeObserver.disconnect();

    const canvas = this.mapCanvasRef?.nativeElement;
    if (canvas) this.resizeObserver.observe(canvas);
    this.pinInners.forEach(pin => this.resizeObserver!.observe(pin.nativeElement));
    this.scheduleRecluster();
  }

  /** Once per frame at most - a resize reports every pin at once. */
  private scheduleRecluster(): void {
    if (this.reclusterFrame) return;
    this.reclusterFrame = requestAnimationFrame(() => {
      this.reclusterFrame = 0;
      this.zone.run(() => this.recluster());
    });
  }

  /**
   * Measures every pin where it is drawn and groups those whose chips really cover one another. Hidden members keep
   * their size (visibility: hidden), so a cluster comes apart on its own once the map is shown bigger.
   */
  private recluster(): void {
    const canvas = this.mapCanvasRef?.nativeElement;
    const width = canvas?.clientWidth ?? 0;
    const height = canvas?.clientHeight ?? 0;
    const items = new Map(this.gridItems.map(item => [item.dashboardDevice.id, item]));

    const boxes: PinBox[] = [];
    if (this.isMap && width && height && this.pinInners) {
      this.pinInners.forEach(({ nativeElement: pin }) => {
        const item = items.get(pin.dataset['pin'] ?? '');
        if (!item || !pin.offsetWidth) return;
        boxes.push({
          id: item.dashboardDevice.id,
          x: (this.mapPercent(item.dashboardDevice.posX) / 100) * width,
          y: (this.mapPercent(item.dashboardDevice.posY) / 100) * height,
          width: pin.offsetWidth,
          height: pin.offsetHeight,
        });
      });
    }

    this.clusters = overlappingGroups(boxes).map(group => {
      const ring = ringLayout(group);
      return {
        key: group.map(b => b.id).sort().join(','),
        x: (ring.x / width) * 100,
        y: (ring.y / height) * 100,
        radius: ring.radius + 'px',
        offsets: ring.offsets,
        size: group.length,
        label: group.map(b => this.pinName(items.get(b.id)!)).filter(name => name).join(', ') || `${group.length} devices`,
      };
    });
    this.clusterOfPin = new Map(this.clusters.flatMap(c => [...c.offsets.keys()].map(id => [id, c] as const)));

    if (this.openCluster && !this.clusters.some(c => c.key === this.openCluster)) {
      this.clusterMenu.close();
    }
  }

  private pinName(item: GridItem): string {
    const ui = item.sensorCube?.preloaded?.[0] ?? item.actuatorCube?.preloaded;
    return ui?.showName || ui?.name || '';
  }

  /** Where a map pin is drawn - see PinPlace. While arranging the map every pin is on its own spot. */
  placeOf(item: GridItem): PinPlace {
    const id = item.dashboardDevice.id;
    const left = `${this.mapPercent(item.dashboardDevice.posX)}%`;
    const top = `${this.mapPercent(item.dashboardDevice.posY)}%`;
    const cluster = this.params.editable ? undefined : this.clusterOfPin.get(id);
    if (!cluster) return { state: 'free', left, top };

    const open = this.openCluster === cluster.key;
    if (open && this.focusedPin === id) {
      return { state: 'focused', left: `${cluster.x}%`, top: `${cluster.y}%`, cluster: cluster.key };
    }

    const offset = cluster.offsets.get(id);
    if (!open || this.focusedPin || !offset) return { state: 'hidden', left, top, cluster: cluster.key };

    return {
      state: 'ring',
      left: `calc(${cluster.x}% + ${offset.dx}px)`,
      top: `calc(${cluster.y}% + ${offset.dy}px)`,
      cluster: cluster.key,
    };
  }

  toggleCluster(cluster: MapCluster): void {
    if (this.openCluster === cluster.key) {
      this.clusterMenu.close();
      return;
    }

    this.clusterMenu.close();
    this.openCluster = cluster.key;
    this.clusterMenu.open();
  }

  /**
   * A pin of the open cluster opened its own menu: it takes the middle and the ring goes away (one menu at a time,
   * like nested pie menus). Its menu closing closes the whole cluster.
   */
  onPinMenu(item: GridItem, open: boolean): void {
    const id = item.dashboardDevice.id;
    if (!this.openCluster || this.clusterOfPin.get(id)?.key !== this.openCluster) return;

    if (open) {
      this.focusedPin = id;
    } else if (this.focusedPin === id) {
      this.clusterMenu.close();
    }
  }

  private isInOpenCluster(target: Node): boolean {
    const pin = target instanceof Element ? target.closest('.map-pin') : null;
    return !!pin && !!this.openCluster && pin.getAttribute('data-cluster') === this.openCluster;
  }

  private buildDashboard(uiSensors: UiSensor[], uiActuators: UiActuator[]): void {
    const sensorMap = new Map<string, UiSensor>(uiSensors.map(s => [s.id, s]));
    const actuatorMap = new Map<string, UiActuator>(uiActuators.map(a => [a.id, a]));

    if (this.dashboard.dashboardDevices) {
      this.dashboard.dashboardDevices.forEach((item) => {
        if (item.sourceType === 'sensor') {
          const preloaded = sensorMap.get(item.deviceId);
          this.sensors.push({
            apiSensor: item,
            cube: {
              id: [item.deviceId],
              visible: true,
              position: { x: item.posX, y: item.posY },
              preloaded: preloaded ? [preloaded] : undefined,
            },
          });
        } else if (item.sourceType === 'actuator') {
          this.actuators.push({
            apiActuator: item,
            cube: {
              id: item.deviceId,
              visible: true,
              position: { x: item.posX, y: item.posY },
              preloaded: actuatorMap.get(item.deviceId),
            },
          });
        }
      });
    }
    this.rebuildGridItems();
  }

  private rebuildGridItems(): void {
    const items: GridItem[] = [
      ...this.sensors.map(s => ({
        dashboardDevice: s.apiSensor,
        sourceType: 'sensor' as const,
        sensorCube: s.cube,
        actuatorCube: null,
      })),
      ...this.actuators.map(a => ({
        dashboardDevice: a.apiActuator,
        sourceType: 'actuator' as const,
        sensorCube: null,
        actuatorCube: a.cube,
      })),
    ];
    this.gridItems = items.sort((a, b) => a.dashboardDevice.posX - b.dashboardDevice.posX);
    this.scheduleRecluster();
  }

  remove(id: string) {
    this.befetcher.removeDashboardDevice(this.dashboard.id, id);

    let index = this.sensors.findIndex(d => d.apiSensor.id === id);
    if (index > -1) {
      this.sensors.splice(index, 1);
      this.rebuildGridItems();
      return;
    }

    index = this.actuators.findIndex(d => d.apiActuator.id === id);
    if (index > -1) {
      this.actuators.splice(index, 1);
      this.rebuildGridItems();
      return;
    }
  }

  addDevice() {
    const typeBefore = this.dashboard.type;
    const dialogRef = this.dialog.open(DasboardAddDeviceDialogComponent, {
      width: '60%',
      maxHeight: '90vh',
      data: { dashboard: this.dashboard, params: this.params },
    });

    dialogRef.afterClosed().subscribe((result) => {
      if (this.isMap && typeBefore !== DashboardType.Map) {
        this.layoutForMap();
      }
      result = result ?? {};
      const nextOrder = this.gridItems.length;

      var actuators = result.actuator as Actuator[];
      if (actuators) {
        actuators.forEach((actuator, i) => {
          const { posX, posY } = this.newDevicePosition(nextOrder + i);
          this.befetcher
            .addDashboardDevice(this.dashboard.id, {
              sourceType: 'actuator',
              deviceId: actuator.id,
              posX,
              posY,
            })
            .subscribe((id) => {
              var device = {
                id: id,
                sourceType: 'actuator',
                deviceId: actuator.id,
                posX,
                posY,
              };
              this.actuators.push({
                apiActuator: device,
                cube: {
                  id: actuator.id,
                  visible: true,
                  position: { x: device.posX, y: device.posY },
                },
              });
              this.rebuildGridItems();
            });
        });
      }
      var sensors = result.sensors as Sensor[];
      if (sensors) {
        sensors.forEach((sensor, i) => {
          const { posX, posY } = this.newDevicePosition(nextOrder + (actuators?.length ?? 0) + i);
          this.befetcher
            .addDashboardDevice(this.dashboard.id, {
              sourceType: 'sensor',
              deviceId: sensor.id,
              posX,
              posY,
            })
            .subscribe((id) => {
              var device = {
                id: id,
                sourceType: 'sensor',
                deviceId: sensor.id,
                posX,
                posY,
              };
              this.sensors.push({
                apiSensor: device,
                cube: {
                  id: [sensor.id],
                  visible: true,
                  position: { x: device.posX, y: device.posY },
                },
              });
              this.rebuildGridItems();
            });
        });
      }
      this.setCursor();
    });

    dialogRef.backdropClick().subscribe((result) => this.setCursor());
    this.setCursor();
  }

  /** Where a newly added device lands: next grid slot, a free map cell, or the old fixed spot. */
  private newDevicePosition(order: number): { posX: number; posY: number } {
    if (this.isGrid) return { posX: order, posY: 0 };
    if (this.isMap) return this.mapCell(order);
    return { posX: 100, posY: 100 };
  }

  // Map pins are laid out in rows of this many until the user drags them where they belong.
  private static readonly mapColumns = 8;

  private mapCell(index: number): { posX: number; posY: number } {
    const columns = DashboardcontentComponent.mapColumns;
    const step = MapScale / (columns + 1);
    const row = Math.floor(index / columns);
    return {
      posX: Math.round(step * ((index % columns) + 1)),
      posY: Math.min(Math.round(step * (row + 1)), MapScale),
    };
  }

  /**
   * Basic (px) and grid (order) positions mean nothing on a map - they would all pile up in its
   * top left corner. On switching to the map, spread the devices in rows, keeping their order.
   */
  private layoutForMap(): void {
    const ordered = [...this.gridItems].sort((a, b) =>
      a.dashboardDevice.posY - b.dashboardDevice.posY || a.dashboardDevice.posX - b.dashboardDevice.posX);
    ordered.forEach((item, index) => {
      const { posX, posY } = this.mapCell(index);
      item.dashboardDevice.posX = posX;
      item.dashboardDevice.posY = posY;
      this.befetcher.editDasboardDevice(this.dashboard.id, { id: item.dashboardDevice.id, posX, posY });
    });
    this.rebuildGridItems();
  }

  /** Stores where a pin was dropped, as a share of the map size. */
  mapDragEnd(event: CdkDragEnd, device: DashboardDeviceApi, canvas: HTMLElement) {
    const area = canvas.getBoundingClientRect();
    // The pin anchor is a zero-size point, so its rect is exactly the dropped position.
    const anchor = event.source.element.nativeElement.getBoundingClientRect();
    event.source.reset();
    if (!area.width || !area.height) return;

    const clamp = (v: number) => Math.min(Math.max(Math.round(v), 0), MapScale);
    const posX = clamp(((anchor.left - area.left) / area.width) * MapScale);
    const posY = clamp(((anchor.top - area.top) / area.height) * MapScale);

    device.posX = posX;
    device.posY = posY;
    this.befetcher.editDasboardDevice(this.dashboard.id, { id: device.id, posX, posY });
    this.scheduleRecluster();
  }

  setCursor() {
    this.sensorCursor = this.params.editable ? 'move' : 'pointer';
  }

  dragEnd(event: CdkDragEnd, rule: DashboardDeviceApi) {
    const transform = event.source.element.nativeElement.style.transform;
    const regex = /translate3d\((-?\d+)px, (-?\d+)px, 0px\)/;
    const matches = transform.match(regex);

    if (matches) {
      const deltaX = parseInt(matches[1], 10);
      const deltaY = parseInt(matches[2], 10);

      const newX = rule.posX + deltaX;
      const newY = rule.posY + deltaY;

      let apiModel: EditDashboardDeviceApi = { id: rule.id, posX: newX, posY: newY };
      rule.posX = newX;
      rule.posY = newY;

      event.source.reset();
      this.befetcher.editDasboardDevice(this.dashboard.id, apiModel);
    }
  }

  dropGridItem(event: CdkDragDrop<GridItem[]>) {
    moveItemInArray(this.gridItems, event.previousIndex, event.currentIndex);
    this.gridItems.forEach((item, index) => {
      if (item.dashboardDevice.posX !== index) {
        item.dashboardDevice.posX = index;
        this.befetcher.editDasboardDevice(this.dashboard.id, {
          id: item.dashboardDevice.id,
          posX: index,
          posY: 0,
        });
      }
    });
  }
}
