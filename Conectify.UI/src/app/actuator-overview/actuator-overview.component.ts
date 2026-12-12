import { Component, OnInit, ChangeDetectionStrategy } from '@angular/core';
import { BEFetcherService } from '../befetcher.service';
import { MessagesService } from '../messages.service';
import { UiActuator } from 'src/models/UiActuator';

@Component({
    selector: 'app-actuator-overview',
    templateUrl: './actuator-overview.component.html',
    styleUrls: ['./actuator-overview.component.css'],
    changeDetection: ChangeDetectionStrategy.Eager,
    standalone: false
})
export class ActuatorOverviewComponent implements OnInit {
  public actuatorIds: {id: string, visible: boolean, preloaded?: UiActuator}[] = [];
  public loaded = false;
  public loadError = false;

  constructor(private be: BEFetcherService, private messenger: MessagesService) { }

  ngOnInit(): void {
    this.be.getUiActuators().subscribe({
      next: (actuators) => {
        // Hidden actuators are left out right away instead of being created and then removed by their cube.
        actuators.forEach(a => this.actuatorIds.push({ id: a.id, visible: a.visible, preloaded: a }));
        this.loaded = true;
      },
      error: (err) => {
        this.messenger.addMessage("Loading actuators failed: " + JSON.stringify(err));
        this.loadError = true;
        this.loaded = true;
      }
    });
  }

  get hasVisible(): boolean {
    return this.actuatorIds.some(a => a.visible);
  }
}
