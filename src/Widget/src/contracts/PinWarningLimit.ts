export interface PinWarningLimit {
    pluginId: string;
    deviceId: string;
    connectorId?: string | null;
    overcurrentAmperes: number;
}
