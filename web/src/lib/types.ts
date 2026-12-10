// Shapes of the gateway's REST API (docs/api.md, docs/openapi.json).

export type Role = "Client" | "Manager" | "Admin"

export interface Paged<T> {
  items: T[]
  totalCount: number
  page: number
  pageSize: number
}

export interface UserAccount {
  id: string
  username: string
  email: string
  role: Role
  isActive: boolean
}

export interface Profile {
  id: string
  firstName: string
  lastName: string
  phoneNumber: string
}

export type DayOfWeek = "Sunday" | "Monday" | "Tuesday" | "Wednesday" | "Thursday" | "Friday" | "Saturday"

export interface PickupSchedule {
  id: string
  farmId: string
  dayOfWeek: DayOfWeek
  openTime: string
  closeTime: string
  version: number
}

export interface Farm {
  id: string
  ownerId: string
  name: string
  description: string
  location: string
  latitude: number | null
  longitude: number | null
  isActive: boolean
  pickupSchedules: PickupSchedule[]
  version: number
}

export type ProductType = "Product" | "PreDefinedBasket" | "SurpriseBasket"

export interface Product {
  id: string
  farmId: string
  farmName: string
  name: string
  description: string
  unit: string
  price: number
  stockQuantity: number
  isAvailable: boolean
  type: ProductType
  availableUntil: string | null
  contents: string | null
  version: number
}

export type OrderStatus = "Pending" | "Confirmed" | "ReadyForPickup" | "PickedUp" | "Cancelled"

export interface OrderItem {
  productId: string
  productName: string
  quantity: number
  unitPrice: number
  totalPrice: number
}

export interface Order {
  id: string
  customerId: string
  farmId: string
  status: OrderStatus
  totalAmount: number
  items: OrderItem[]
  notes: string | null
  cancellationReason: string | null
  createdAt: string
  updatedAt: string | null
  version: number
}

export interface Review {
  id: string
  orderId: string
  customerId: string
  farmId: string
  rating: number
  comment: string
  createdAt: string
}

export type NotificationType =
  "OrderCreated" | "OrderStatusChanged" | "OrderCancelled" | "SensorAlert" | "ReviewCreated"

export interface AppNotification {
  id: string
  type: NotificationType
  title: string
  message: string
  relatedEntityId: string
  farmId: string
  createdAt: string
  readAt: string | null
}

export interface NotificationPage extends Paged<AppNotification> {
  unreadCount: number
}

export type SensorType = "Humidity" | "Temperature"

export interface Reading {
  id: string
  farmId: string
  sensorId: string
  type: SensorType
  value: number
  unit: string
  timestamp: string
}

export interface Alert {
  id: string
  farmId: string
  type: SensorType
  value: number
  minValue: number
  maxValue: number
  unit: string
  description: string
  weatherContext: string | null
  createdAt: string
  acknowledgedAt: string | null
}

export interface Threshold {
  type: SensorType
  minValue: number
  maxValue: number
  unit: string
  updatedAt: string | null
  version: number
}

// The cluster orchestrator (Admin): GET /api/cluster, POST /api/cluster/plans, POST /api/cluster/changes.
export type ClusterActionType =
  | "scale"
  | "set_resources"
  | "autoscale"
  | "disable_autoscaling"
  | "limit_namespace_cpu"
  | "restrict_ingress"
  | "restart"

export interface ClusterAction {
  type: ClusterActionType
  target: string | null
  replicas?: number | null
  minReplicas?: number | null
  maxReplicas?: number | null
  cpuUtilization?: number | null
  cpuRequest?: string | null
  cpuLimit?: string | null
  memoryRequest?: string | null
  memoryLimit?: string | null
  allowFrom?: string[] | null
}

export interface DeploymentState {
  name: string
  desiredReplicas: number
  readyReplicas: number
  cpuRequest: string
  cpuLimit: string
  memoryRequest: string
  memoryLimit: string
  autoscalingMinReplicas: number | null
  autoscalingMaxReplicas: number | null
  protected: boolean
}

export interface GuardrailLimits {
  minReplicas: number
  maxReplicas: number
  maxCpuLimit: string
  maxMemoryLimit: string
  minMemoryLimit: string
  maxActions: number
}

export interface ClusterState {
  namespace: string
  deployments: DeploymentState[]
  limits: GuardrailLimits
}

export interface PlannedAction {
  action: ClusterAction
  summary: string
  manifest: string
  violations: string[]
}

export interface ClusterPlan {
  interpretation: string
  actions: PlannedAction[]
  allowed: boolean
  model: string
}

export interface AppliedChanges {
  results: { action: ClusterAction; summary: string }[]
}
