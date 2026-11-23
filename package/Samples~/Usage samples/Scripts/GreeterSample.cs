using Company.PackageName;
using UnityEngine;

/// <summary>Sample component: logs a greeting from the package when the scene starts.</summary>
public class GreeterSample : MonoBehaviour {
    [SerializeField] string _name = "Sample";

    void Start() => Debug.Log(Greeter.Greet(_name));
}
