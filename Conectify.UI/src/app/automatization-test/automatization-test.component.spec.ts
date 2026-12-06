import { ComponentFixture, TestBed } from '@angular/core/testing';
import { configureAppTestBed } from 'src/testing/app-testing';
import { ValueInitRule } from 'src/models/Automatization/ValueInitRule';

import { AutomatizationTestComponent } from './automatization-test.component';

describe('AutomatizationTestComponent', () => {
  let component: AutomatizationTestComponent;
  let fixture: ComponentFixture<AutomatizationTestComponent>;

  beforeEach(async () => {
    const rule = new ValueInitRule('rule', 'behaviour', '{"Event":"Action"}', { Name: '', SourceSensorId: '', Event: 'all' }, 'Kitchen', '');
    rule.outputs = [{ id: 'output', index: 0 }];

    await configureAppTestBed({ dialogData: { rule } });
  });

  beforeEach(() => {
    fixture = TestBed.createComponent(AutomatizationTestComponent);
    component = fixture.componentInstance;
    fixture.detectChanges();
  });

  it('should create', () => {
    expect(component).toBeTruthy();
  });

  it('sends the event type an ON EVENT block filters on', () => {
    expect(component.type).toBe('Action');
  });
});
