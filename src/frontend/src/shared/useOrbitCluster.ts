import { useCallback, useEffect, useRef, useState } from 'react';
import { HubConnectionBuilder, HubConnectionState } from '@microsoft/signalr';
import { fetchHealth, fetchNodeEvents, fetchNodes, fetchSystemCapabilities } from './api';
import type {
  ClusterSnapshotDto, ConnectionState, DeploymentInstanceDto, ExperimentProgressDto, HealthDto, NodeEventDto,
  NodeSummaryDto,
  RoutingSnapshotDto, SystemCapabilitiesDto, TelemetrySampleDto, TrafficPulseDto,
} from './types';

export type TelemetryListener = (sample: TelemetrySampleDto) => void;
export type DeploymentListener = (deployment: DeploymentInstanceDto) => void;
export type RoutingListener = (snapshot: RoutingSnapshotDto) => void;
export type ExperimentProgressListener = (progress: ExperimentProgressDto) => void;
export type TrafficPulseListener = (pulse: TrafficPulseDto) => void;

const sortNodes = (list: NodeSummaryDto[]) => [...list].sort((a, b) => a.nodeId.localeCompare(b.nodeId));

export function useNow(intervalMs = 1000) {
  const [now, setNow] = useState(Date.now);
  useEffect(() => {
    const timer = window.setInterval(() => setNow(Date.now()), intervalMs);
    return () => window.clearInterval(timer);
  }, [intervalMs]);
  return now;
}

export function useOrbitCluster() {
  const [connectionState, setConnectionState] = useState<ConnectionState>('Connecting');
  const [nodes, setNodes] = useState<NodeSummaryDto[]>([]);
  const [events, setEvents] = useState<NodeEventDto[]>([]);
  const [latestSampleByNode, setSamples] = useState<Record<string, TelemetrySampleDto>>({});
  const [health, setHealth] = useState<HealthDto | null>(null);
  const [capabilities, setCapabilities] = useState<SystemCapabilitiesDto | null>(null);
  const [syncCount, setSyncCount] = useState(0);
  const listeners = useRef(new Set<TelemetryListener>());
  const deploymentListeners = useRef(new Set<DeploymentListener>());
  const routingListeners = useRef(new Set<RoutingListener>());
  const experimentListeners = useRef(new Set<ExperimentProgressListener>());
  const trafficPulseListeners = useRef(new Set<TrafficPulseListener>());

  const subscribeTelemetry = useCallback((listener: TelemetryListener) => {
    listeners.current.add(listener);
    return () => {
      listeners.current.delete(listener);
    };
  }, []);

  const subscribeDeployments = useCallback((listener: DeploymentListener) => {
    deploymentListeners.current.add(listener);
    return () => {
      deploymentListeners.current.delete(listener);
    };
  }, []);

  const subscribeRouting = useCallback((listener: RoutingListener) => {
    routingListeners.current.add(listener);
    return () => {
      routingListeners.current.delete(listener);
    };
  }, []);

  const subscribeExperimentProgress = useCallback((listener: ExperimentProgressListener) => {
    experimentListeners.current.add(listener);
    return () => {
      experimentListeners.current.delete(listener);
    };
  }, []);

  const subscribeTrafficPulse = useCallback((listener: TrafficPulseListener) => {
    trafficPulseListeners.current.add(listener);
    return () => {
      trafficPulseListeners.current.delete(listener);
    };
  }, []);

  useEffect(() => {
    let disposed = false;
    let synced = false;
    let hasCapabilities = false;
    let retry: number | undefined;
    let starting: Promise<void> = Promise.resolve();

    const connection = new HubConnectionBuilder().withUrl('/hubs/orbit').withAutomaticReconnect().build();

    const sync = async () => {
      if (disposed || connection.state !== HubConnectionState.Connected) return;
      try {
        const snapshot = await connection.invoke<ClusterSnapshotDto>('GetClusterSnapshot');
        if (disposed) return;
        synced = true;
        setNodes(sortNodes(snapshot.nodes));
        setEvents(snapshot.recentEvents.slice(0, 100));
        setSamples({});
        setSyncCount((count) => count + 1);
      } catch (error) {
        if (disposed) return;
        console.warn('Cluster snapshot failed, retrying', error);
        retry = window.setTimeout(sync, 3000);
      }
    };

    const start = () => {
      if (disposed) return;
      starting = connection.start().then(
        () => {
          if (disposed) return;
          setConnectionState('Connected');
          void sync();
        },
        () => {
          if (disposed) return;
          setConnectionState('Disconnected');
          retry = window.setTimeout(start, 3000);
        },
      );
    };

    connection.on('NodeUpdated', (node: NodeSummaryDto) =>
      setNodes((prev) => sortNodes([...prev.filter((n) => n.nodeId !== node.nodeId), node])));
    connection.on('TelemetryUpdated', (sample: TelemetrySampleDto) => {
      setSamples((prev) => ({ ...prev, [sample.nodeId]: sample }));
      listeners.current.forEach((listener) => listener(sample));
    });
    connection.on('NodeEventLogged', (event: NodeEventDto) =>
      setEvents((prev) => (prev.some((e) => e.id === event.id) ? prev : [event, ...prev].slice(0, 100))));
    connection.on('DeploymentUpdated', (deployment: DeploymentInstanceDto) =>
      deploymentListeners.current.forEach((listener) => listener(deployment)));
    connection.on('RoutingStatsUpdated', (snapshot: RoutingSnapshotDto) =>
      routingListeners.current.forEach((listener) => listener(snapshot)));
    connection.on('ExperimentProgress', (progress: ExperimentProgressDto) =>
      experimentListeners.current.forEach((listener) => listener(progress)));
    connection.on('TrafficPulse', (pulse: TrafficPulseDto) =>
      trafficPulseListeners.current.forEach((listener) => listener(pulse)));
    connection.onreconnecting(() => setConnectionState('Reconnecting'));
    connection.onreconnected(() => {
      setConnectionState('Connected');
      void sync();
    });
    // Automatic reconnect gives up after a few attempts; keep trying from scratch.
    connection.onclose(() => {
      if (disposed) return;
      setConnectionState('Disconnected');
      retry = window.setTimeout(start, 3000);
    });

    const poll = () => {
      fetchHealth().then(
        (h) => !disposed && setHealth(h),
        () => !disposed && setHealth(null),
      );
      if (!hasCapabilities) {
        fetchSystemCapabilities().then(
          (c) => {
            hasCapabilities = true;
            if (!disposed) setCapabilities(c);
          },
          () => undefined,
        );
      }
    };

    start();
    poll();
    const pollTimer = window.setInterval(poll, 10_000);

    Promise.all([fetchNodes(), fetchNodeEvents()]).then(
      ([restNodes, restEvents]) => {
        if (disposed || synced) return;
        setNodes(sortNodes(restNodes));
        setEvents(restEvents);
      },
      () => undefined,
    );

    return () => {
      disposed = true;
      window.clearTimeout(retry);
      window.clearInterval(pollTimer);
      // Stop only after start settles, which avoids the StrictMode abort race.
      void starting.then(() => connection.stop()).catch(() => undefined);
    };
  }, []);

  return {
    connectionState, nodes, events, latestSampleByNode, health, capabilities, syncCount,
    subscribeTelemetry, subscribeDeployments, subscribeRouting, subscribeExperimentProgress, subscribeTrafficPulse,
  };
}

export type OrbitCluster = ReturnType<typeof useOrbitCluster>;
