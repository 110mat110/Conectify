import { Component, OnInit, ChangeDetectionStrategy } from '@angular/core';
import { BEFetcherService } from '../befetcher.service';
import { MessagesService } from '../messages.service';
import { forkJoin } from 'rxjs';
import { UiSensor } from 'src/models/UiSensor';

@Component({
    selector: 'app-sensor-overview',
    templateUrl: './sensor-overview.component.html',
    styleUrls: ['./sensor-overview.component.css'],
    changeDetection: ChangeDetectionStrategy.Eager,
    standalone: false
})
export class SensorOverviewComponent implements OnInit {
  public sensors: {id: string[], visible: boolean, preloaded?: UiSensor[]}[] = [];
  public loaded = false;
  public loadError = false;

  constructor(private be: BEFetcherService, private messenger: MessagesService) {
  }

  ngOnInit(): void {
    forkJoin({
      uiSensors: this.be.getUiSensors(),
      devices: this.be.getAllDevices()
    }).subscribe({
      next: ({ uiSensors, devices }) => {
        const sensorMap = new Map<string, UiSensor>(uiSensors.map(s => [s.id, s]));
        // Hidden sensors are left out right away instead of being created and then removed by their cube.
        const addSingles = (list: UiSensor[]) => list.forEach(s => this.sensors.push({ id: [s.id], visible: s.visible, preloaded: [s] }));

        const combos = devices.filter(x => x.metadata?.some(md => md.name === "combo" && md.numericValue === 1));

        if (combos.length > 0) {
          const comboSensorRequests = combos.map(device =>
            this.be.getAllSensorsForDevice(device.id)
          );

          forkJoin(comboSensorRequests).subscribe({
            next: sensorArrays => {
              const comboSensorIds = new Set<string>();
              sensorArrays.forEach(sensorList => {
                const ids = sensorList.map(s => s.id);
                const preloaded = ids.map(id => sensorMap.get(id)).filter(s => s !== undefined) as UiSensor[];
                this.sensors.push({ id: ids, visible: true, preloaded });
                ids.forEach(id => comboSensorIds.add(id));
              });

              addSingles(uiSensors.filter(s => !comboSensorIds.has(s.id)));
              this.loaded = true;
            },
            error: err => this.onError(err),
          });
        } else {
          addSingles(uiSensors);
          this.loaded = true;
        }
      },
      error: err => this.onError(err),
    });
  }

  private onError(err: unknown): void {
    this.messenger.addMessage("Loading sensors failed: " + JSON.stringify(err));
    this.loadError = true;
    this.loaded = true;
  }

  get hasVisible(): boolean {
    return this.sensors.some(s => s.visible);
  }
}
