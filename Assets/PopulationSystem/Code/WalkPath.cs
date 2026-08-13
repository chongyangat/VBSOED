using System;
using System.Collections.Generic;
using UnityEngine;

[Serializable]
public class WalkPath : MonoBehaviour
{
	public enum EnumDir
	{
		Forward,
		Backward,
		HugLeft,
		HugRight,
		WeaveLeft,
		WeaveRight
	}

	public enum EnumMove
	{
		Walk,
		Run
	}

	public GameObject[] peoplePrefabs;

	public List<Vector3> pathPoint = new List<Vector3>();

	public List<GameObject> pathPointTransform = new List<GameObject>();

	public Vector3[,] points;

	[Tooltip("并行路线的数量")]
	public int numberOfWays;

	private int[] pointLength = new int[10];

	public float lineSpacing;

	public float density;

	public bool loopPath;

	public EnumDir direction;

	public EnumMove _moveType;

	public float moveSpeed = 1f;

	public bool[] _forward;

	public bool isWalk;

	public GameObject par;

	public Vector3 getNextPoint(int w, int index)
	{
		return points[w, index];
	}

	public Vector3 getStartPoint(int w)
	{
		return points[w, 1];
	}

	public int getPointsTotal(int w)
	{
		return pointLength[w];
	}

	private void Awake()
	{
		DrawCurved(withDraw: false);
	}

	public void OnDrawGizmos()
	{
		DrawCurved(withDraw: true);
	}

	public void DrawCurved(bool withDraw)
	{
		if (numberOfWays < 1)
		{
			numberOfWays = 1;
		}
		if (lineSpacing < 0.6f)
		{
			lineSpacing = 0.6f;
		}
		if (density < 0.1f)
		{
			density = 0.1f;
		}
		if (moveSpeed < 0.1f)
		{
			moveSpeed = 0.1f;
		}
		_forward = new bool[numberOfWays];
		isWalk = _moveType.ToString() == "Walk";
		for (int i = 0; i < numberOfWays; i++)
		{
			if (direction.ToString() == "Forward")
			{
				_forward[i] = true;
			}
			else if (direction.ToString() == "Backward")
			{
				_forward[i] = false;
			}
			else if (direction.ToString() == "HugLeft")
			{
				if ((i + 2) % 2 == 0)
				{
					_forward[i] = true;
				}
				else
				{
					_forward[i] = false;
				}
			}
			else if (direction.ToString() == "HugRight")
			{
				if ((i + 2) % 2 == 0)
				{
					_forward[i] = false;
				}
				else
				{
					_forward[i] = true;
				}
			}
			else if (direction.ToString() == "WeaveLeft")
			{
				if (i == 1 || i == 2 || (i - 1) % 4 == 0 || (i - 2) % 4 == 0)
				{
					_forward[i] = false;
				}
				else
				{
					_forward[i] = true;
				}
			}
			else if (direction.ToString() == "WeaveRight")
			{
				if (i == 1 || i == 2 || (i - 1) % 4 == 0 || (i - 2) % 4 == 0)
				{
					_forward[i] = true;
				}
				else
				{
					_forward[i] = false;
				}
			}
		}
		if (pathPoint.Count < 2)
		{
			return;
		}
		points = new Vector3[numberOfWays + 2, pathPoint.Count + 2];
		pointLength[0] = pathPoint.Count + 2;
		for (int j = 0; j < pathPoint.Count; j++)
		{
			ref Vector3 reference = ref points[0, j + 1];
			reference = pathPointTransform[j].transform.position;
		}
		ref Vector3 reference2 = ref points[0, 0];
		reference2 = points[0, 1];
		ref Vector3 reference3 = ref points[0, pointLength[0] - 1];
		reference3 = points[0, pointLength[0] - 2];
		for (int k = 0; k < pointLength[0]; k++)
		{
			if (k != 0 && withDraw)
			{
				Gizmos.color = (_forward[0] ? Color.green : Color.red);
				Gizmos.DrawLine(points[0, k], points[0, k - 1]);
			}
		}
		if (loopPath && withDraw)
		{
			Gizmos.color = (_forward[0] ? Color.green : Color.red);
			Gizmos.DrawLine(points[0, 1], points[0, pointLength[0] - 2]);
		}
		for (int l = 1; l < numberOfWays; l++)
		{
			if (numberOfWays <= 1)
			{
				continue;
			}
			if (!loopPath)
			{
				Vector3 vector = points[0, 2] - points[0, 1];
				Vector3 vector2 = vector;
				vector2 = Quaternion.Euler(0f, -90f, 0f) * vector2;
				if (l % 2 == 0)
				{
					vector2 = vector2.normalized * ((float)l * 0.5f * lineSpacing);
				}
				else if (l % 2 == 1)
				{
					vector2 = vector2.normalized * ((float)(l + 1) * 0.5f * lineSpacing);
				}
				Vector3 vector3 = Vector3.zero;
				if (l % 2 == 1)
				{
					vector3 = points[0, 1] - vector2;
				}
				else if (l % 2 == 0)
				{
					vector3 = points[0, 1] + vector2;
				}
				vector3.y = points[0, 1].y;
				points[l, 0] = vector3;
				points[l, 1] = vector3;
				Vector3 vector4 = points[0, pointLength[0] - 3] - points[0, pointLength[0] - 2];
				Vector3 vector5 = vector4;
				vector5 = Quaternion.Euler(0f, 90f, 0f) * vector5;
				if (l % 2 == 0)
				{
					vector5 = vector5.normalized * ((float)l * 0.5f * lineSpacing);
				}
				else if (l % 2 == 1)
				{
					vector5 = vector5.normalized * ((float)(l + 1) * 0.5f * lineSpacing);
				}
				Vector3 vector6 = Vector3.zero;
				if (l % 2 == 1)
				{
					vector6 = points[0, pointLength[0] - 2] - vector5;
				}
				else if (l % 2 == 0)
				{
					vector6 = points[0, pointLength[0] - 2] + vector5;
				}
				vector6.y = points[0, pointLength[0] - 2].y;
				points[l, pointLength[0] - 2] = vector6;
				points[l, pointLength[0] - 1] = vector6;
			}
			else
			{
				Vector3 vector7 = points[0, pointLength[0] - 2] - points[0, 1];
				Vector3 vector8 = points[0, 1] - points[0, 2];
				Vector3 vector9 = vector8;
				Vector3 vector10 = vector7;
				float num = Mathf.DeltaAngle(Mathf.Atan2(vector9.x, vector9.z) * 57.29578f, Mathf.Atan2(vector10.x, vector10.z) * 57.29578f);
				if (l % 2 == 0)
				{
					vector9 = vector9.normalized * ((float)l * 0.5f * lineSpacing);
				}
				else if (l % 2 == 1)
				{
					vector9 = vector9.normalized * ((float)(l + 1) * 0.5f * lineSpacing);
				}
				vector9 = Quaternion.Euler(0f, 90f + num / 2f, 0f) * vector9;
				Vector3 vector11 = Vector3.zero;
				if (l % 2 == 1)
				{
					vector11 = points[0, 1] - vector9;
				}
				else if (l % 2 == 0)
				{
					vector11 = points[0, 1] + vector9;
				}
				vector11.y = points[0, 1].y;
				points[l, 1] = vector11;
				points[l, 0] = vector11;
				Vector3 vector12 = points[0, pointLength[0] - 2] - points[0, 1];
				Vector3 vector13 = points[0, pointLength[0] - 3] - points[0, pointLength[0] - 2];
				Vector3 vector14 = vector13;
				Vector3 vector15 = vector12;
				float num2 = Mathf.DeltaAngle(Mathf.Atan2(vector14.x, vector14.z) * 57.29578f, Mathf.Atan2(vector15.x, vector15.z) * 57.29578f);
				if (l % 2 == 0)
				{
					vector14 = vector14.normalized * ((float)l * 0.5f * lineSpacing);
				}
				else if (l % 2 == 1)
				{
					vector14 = vector14.normalized * ((float)(l + 1) * 0.5f * lineSpacing);
				}
				vector14 = Quaternion.Euler(0f, 90f + num2 / 2f, 0f) * vector14;
				Vector3 vector16 = Vector3.zero;
				if (l % 2 == 1)
				{
					vector16 = points[0, pointLength[0] - 2] - vector14;
				}
				else if (l % 2 == 0)
				{
					vector16 = points[0, pointLength[0] - 2] + vector14;
				}
				vector16.y = points[0, pointLength[0] - 2].y;
				points[l, pointLength[0] - 2] = vector16;
				points[l, pointLength[0] - 1] = vector16;
			}
			for (int m = 2; m < pointLength[0] - 2; m++)
			{
				Vector3 vector17 = points[0, m] - points[0, m + 1];
				Vector3 vector18 = points[0, m - 1] - points[0, m];
				Vector3 vector19 = vector18;
				Vector3 vector20 = vector17;
				float num3 = Mathf.DeltaAngle(Mathf.Atan2(vector19.x, vector19.z) * 57.29578f, Mathf.Atan2(vector20.x, vector20.z) * 57.29578f);
				if (l % 2 == 0)
				{
					vector19 = vector19.normalized * ((float)l * 0.5f * lineSpacing);
				}
				else if (l % 2 == 1)
				{
					vector19 = vector19.normalized * ((float)(l + 1) * 0.5f * lineSpacing);
				}
				vector19 = Quaternion.Euler(0f, 90f + num3 / 2f, 0f) * vector19;
				Vector3 vector21 = Vector3.zero;
				if (l % 2 == 1)
				{
					vector21 = points[0, m] - vector19;
				}
				else if (l % 2 == 0)
				{
					vector21 = points[0, m] + vector19;
				}
				vector21.y = points[0, m].y;
				points[l, m] = vector21;
				if (withDraw)
				{
					Gizmos.color = (_forward[l] ? Color.green : Color.red);
					Gizmos.DrawLine(points[l, m - 1], points[l, m]);
				}
			}
			if (withDraw)
			{
				Gizmos.color = (_forward[l] ? Color.green : Color.red);
				Gizmos.DrawLine(points[l, pointLength[0] - 2], points[l, pointLength[0] - 3]);
			}
			if (withDraw && loopPath)
			{
				Gizmos.color = (_forward[l] ? Color.green : Color.red);
				Gizmos.DrawLine(points[l, 1], points[l, pointLength[0] - 2]);
			}
		}
	}

	public void SpawnOnePeople(int w, bool forward, float mSpeed)
	{
		int num = UnityEngine.Random.Range(0, peoplePrefabs.Length);
		GameObject gameObject = base.gameObject;
		gameObject = (forward ? (UnityEngine.Object.Instantiate((UnityEngine.Object)peoplePrefabs[num], points[w, 1], Quaternion.identity) as GameObject) : (UnityEngine.Object.Instantiate((UnityEngine.Object)peoplePrefabs[num], points[w, pointLength[0] - 2], Quaternion.identity) as GameObject));
		MovePath movePath = gameObject.AddComponent<MovePath>();
		gameObject.transform.parent = par.transform;
		movePath.walkPath = base.gameObject;
		string anim = ((!isWalk) ? "run" : "walk");
		if (!forward)
		{
			movePath.MyStart(w, pointLength[0] - 2, anim, loopPath, forward, mSpeed);
			gameObject.transform.LookAt(points[w, pointLength[0] - 3]);
		}
		else
		{
			movePath.MyStart(w, 1, anim, loopPath, forward, mSpeed);
			gameObject.transform.LookAt(points[w, 2]);
		}
	}

	public void SpawnPeople()
	{
		if (par == null)
		{
			par = new GameObject();
			par.transform.parent = base.gameObject.transform;
			par.name = "people";
		}
		int num = (loopPath ? (pointLength[0] - 1) : (pointLength[0] - 2));
		for (int i = 0; i < numberOfWays; i++)
		{
			float num2 = moveSpeed + UnityEngine.Random.Range(moveSpeed * -0.15f, moveSpeed * 0.15f);
			for (int j = 1; j < num; j++)
			{
				bool flag = false;
				if (direction.ToString() == "Forward")
				{
					flag = true;
				}
				else if (direction.ToString() == "Backward")
				{
					flag = false;
				}
				else if (direction.ToString() == "HugLeft")
				{
					flag = (i + 2) % 2 == 0;
				}
				else if (direction.ToString() == "HugRight")
				{
					flag = (((i + 2) % 2 != 0) ? true : false);
				}
				else if (direction.ToString() == "WeaveLeft")
				{
					flag = ((i != 1 && i != 2 && (i - 1) % 4 != 0 && (i - 2) % 4 != 0) ? true : false);
				}
				else if (direction.ToString() == "WeaveRight")
				{
					flag = ((i == 1 || i == 2 || (i - 1) % 4 == 0 || (i - 2) % 4 == 0) ? true : false);
				}
				Vector3 zero = Vector3.zero;
				zero = ((!loopPath || j != num - 1) ? (points[i, j + 1] - points[i, j]) : (points[i, 1] - points[i, num]));
				float magnitude = zero.magnitude;
				int num3 = (int)(density / 5f * magnitude);
				if (num3 < 1)
				{
					num3 = 1;
				}
				float num4 = magnitude / (float)num3;
				float minInclusive = 0f;
				for (int k = 0; k < num3; k++)
				{
					float num5 = 0f;
					num5 = ((k != 0) ? UnityEngine.Random.Range(minInclusive, (float)(k + 1) * num4 - 0.5f) : UnityEngine.Random.Range(minInclusive, num4 - 0.5f));
					minInclusive = num5 + 0.5f;
					int num6 = UnityEngine.Random.Range(0, peoplePrefabs.Length);
					GameObject gameObject = base.gameObject;
					gameObject = ((!flag) ? (UnityEngine.Object.Instantiate((UnityEngine.Object)peoplePrefabs[num6], points[i, j] + zero * (num5 / magnitude), Quaternion.identity) as GameObject) : (UnityEngine.Object.Instantiate((UnityEngine.Object)peoplePrefabs[num6], points[i, j] + zero * (num5 / magnitude), Quaternion.identity) as GameObject));
					MovePath movePath = gameObject.AddComponent<MovePath>();
					gameObject.transform.parent = par.transform;
					movePath.walkPath = base.gameObject;
					string anim = ((!isWalk) ? "run" : "walk");
					movePath.MyStart(i, j, anim, loopPath, flag, num2);
				}
			}
		}
	}
}
