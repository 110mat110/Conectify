import { DashboardDeviceApi } from "./DashboardDevice";

export enum DashboardType {
    Basic = 0,
    Grid = 1,
    Map = 2,
}

// Map dashboards keep device positions as a share of the map size (0..MapScale on both axes),
// so a pin stays on the same spot of the picture whatever the screen size is.
export const MapScale = 10000;

export interface DashboardApi {
    id:string;
    name:string;
    background: string;
    type: number; // DashboardType: 0 = Basic, 1 = Grid, 2 = Map
    // Version (upload time) of the map background, null/undefined when none was uploaded.
    mapVersion?: number | null;
    dashboardDevices: DashboardDeviceApi[];
}