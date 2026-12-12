export interface Metadata{
    id: string,
    name: string,
    numericValue: number,
    stringValue: string,
    unit: string;
    minVal: number,
    maxVal: number,
    metadataId: string
}

export interface ApiMetadata{
    name: string,
    id: string,
    exclusive: boolean
}

export interface ApiMetadataConnector{
    /** Id of the metadata being edited; left out when a new one is added. */
    id?: string,
    name: string,
    numericValue: number | null,
    stringValue: string,
    unit: string;
    minVal: number | null,
    maxVal: number | null,
    metadataId: string,
    deviceId: string,
    typeValue: number,
}

/** What a metadata connector hangs on; each kind has its own endpoint on the server. */
export type MetadataTargetKind = 'device' | 'sensor' | 'actuator';

/**
 * Device metadata whose StringValue is the page the Things "Panel" tab shows instead of http://{ip}/.
 * "<server>" in it is replaced by the host the app talks to, see AdressesService.resolveServerLink.
 */
export const SOURCE_METADATA = "Source";