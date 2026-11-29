import { ComponentFixture, TestBed } from '@angular/core/testing';
import { configureAppTestBed } from 'src/testing/app-testing';
import { DelayRule } from 'src/models/Automatization/DelayRule';

import { AutomatizationEditComponent } from './automatization-edit.component';

describe('AutomatizationEditComponent', () => {
  let component: AutomatizationEditComponent;
  let fixture: ComponentFixture<AutomatizationEditComponent>;

  beforeEach(async () => {
    await configureAppTestBed({
      dialogData: { rule: new DelayRule('rule', '768fe726-caff-4120-a7f1-3d4c3c6817ac', '', { Delay: '00:00:10' }, 'Delay', '') }
    });

    fixture = TestBed.createComponent(AutomatizationEditComponent);
    component = fixture.componentInstance;
    fixture.detectChanges();
  });

  it('should create', () => {
    expect(component).toBeTruthy();
  });
});
