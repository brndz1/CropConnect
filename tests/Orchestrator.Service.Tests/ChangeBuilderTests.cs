using k8s;
using k8s.Models;
using Orchestrator.Service.Domain;
using Orchestrator.Service.Protos;

namespace Orchestrator.Service.Tests;

public class ChangeBuilderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);
    private readonly ChangeBuilder _builder = new(new FixedTime(Now));
    private readonly ClusterSnapshot _cluster = TestCluster.Snapshot();

    [Fact]
    public void Scaling_patches_only_the_replicas()
    {
        var change = _builder.Build(TestCluster.Scale("farms-service", 4), _cluster);

        Assert.Equal(ChangeKind.PatchDeployment, change.Kind);
        Assert.Equal("Scale farms-service from 1 to 4 replica(s)", change.Summary);
        Assert.Contains("replicas: 4", change.Manifest);
        Assert.DoesNotContain("template", KubernetesJson.Serialize(change.Body));
    }

    [Fact]
    public void Resources_patch_the_main_container_by_name()
    {
        var change = _builder.Build(new ClusterAction { Type = ActionTypes.SetResources, Target = "farms-service", CpuLimit = "750m" }, _cluster);

        var container = Assert.Single(((V1Deployment)change.Body).Spec.Template.Spec.Containers);
        Assert.Equal("farms-service", container.Name);
        Assert.Equal("750m", container.Resources.Limits["cpu"].ToString());
        Assert.Null(container.Resources.Requests);
        Assert.Equal("orchestrator", change.Body is V1Deployment d ? d.Metadata.Annotations[ChangeBuilder.ChangedByAnnotation] : null);
    }

    [Fact]
    public void Autoscaling_creates_a_cpu_utilization_autoscaler()
    {
        var change = _builder.Build(new ClusterAction { Type = ActionTypes.Autoscale, Target = "farms-service", MinReplicas = 2, MaxReplicas = 4, CpuUtilization = 60 }, _cluster);

        var hpa = (V2HorizontalPodAutoscaler)change.Body;
        Assert.Equal(ChangeKind.UpsertHorizontalPodAutoscaler, change.Kind);
        Assert.Equal("farms-service", hpa.Spec.ScaleTargetRef.Name);
        Assert.Equal(2, hpa.Spec.MinReplicas);
        Assert.Equal(4, hpa.Spec.MaxReplicas);
        Assert.Equal(60, Assert.Single(hpa.Spec.Metrics).Resource.Target.AverageUtilization);
    }

    [Fact]
    public void A_namespace_cpu_limit_is_a_limit_range()
    {
        var change = _builder.Build(new ClusterAction { Type = ActionTypes.LimitNamespaceCpu, CpuLimit = "500m", CpuRequest = "50m" }, _cluster);

        var item = Assert.Single(((V1LimitRange)change.Body).Spec.Limits);
        Assert.Equal("Container", item.Type);
        Assert.Equal("500m", item.Max["cpu"].ToString());
        Assert.Equal("500m", item.DefaultProperty["cpu"].ToString());
        Assert.Equal("50m", item.DefaultRequest["cpu"].ToString());
        Assert.Contains("kind: LimitRange", change.Manifest);
    }

    [Fact]
    public void Restricting_ingress_selects_the_pods_by_their_labels()
    {
        var change = _builder.Build(new ClusterAction { Type = ActionTypes.RestrictIngress, Target = "farms-service", AllowFrom = { "api-gateway", "orders-service" } }, _cluster);

        var policy = (V1NetworkPolicy)change.Body;
        Assert.Equal("farms-service-ingress", policy.Metadata.Name);
        Assert.Equal("farms-service", policy.Spec.PodSelector.MatchLabels["app.kubernetes.io/name"]);
        Assert.Equal(["api-gateway", "orders-service"], Assert.Single(policy.Spec.Ingress).FromProperty.Select(p => p.PodSelector.MatchLabels["app.kubernetes.io/name"]));
    }

    [Fact]
    public void A_restart_stamps_the_pod_template()
    {
        var change = _builder.Build(new ClusterAction { Type = ActionTypes.Restart, Target = "farms-service" }, _cluster);

        Assert.Equal(Now.ToString("O"), ((V1Deployment)change.Body).Spec.Template.Metadata.Annotations["kubectl.kubernetes.io/restartedAt"]);
    }

    [Fact]
    public void Disabling_autoscaling_deletes_the_autoscaler()
    {
        var change = _builder.Build(new ClusterAction { Type = ActionTypes.DisableAutoscaling, Target = "orders-service" }, _cluster);

        Assert.Equal(ChangeKind.DeleteHorizontalPodAutoscaler, change.Kind);
        Assert.StartsWith("# Deleted", change.Manifest);
        Assert.Contains("keeps its current 2 replica(s)", change.Summary);
    }
}
